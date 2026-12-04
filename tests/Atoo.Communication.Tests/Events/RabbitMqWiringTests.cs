using System.Net;
using System.Text;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Tests.Support;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;

namespace Atoo.Communication.Tests.Events;

/// <summary>
/// Un vrai RabbitMQ (même image qu'atoo-infra), avec les files du service
/// déclarées comme dans <c>atoo-infra/rabbitmq/definitions.json</c> : file
/// quorum, file d'erreur par <c>atoo.dlx</c>, 5 livraisons au plus.
/// </summary>
/// <remarks>
/// Le service, lui, ne déclare rien : c'est le test qui joue le rôle
/// d'atoo-infra. On vérifie ici le câblage (confirmation après écriture,
/// file d'erreur, files lues) ; les règles sont dans StaffAccessMessageTests.
/// </remarks>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    public const string Password = "mot-de-passe-de-test-rabbitmq";
    public const string Queue = "communication.catalogue-events";

    /// <summary>Les réservations : confirmations, arrivées, départs, annulations.</summary>
    public const string ReservationQueue = "communication.reservation-events";

    private readonly RabbitMqContainer _container = new RabbitMqBuilder("rabbitmq:4.1-management")
        .WithUsername("communication")
        .WithPassword(Password)
        .Build();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var connection = await ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.ExchangeDeclareAsync("atoo.dlx", ExchangeType.Direct, durable: true);
        foreach (var queue in new[] { Queue, ReservationQueue })
        {
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, new Dictionary<string, object?>
            {
                ["x-queue-type"] = "quorum",
                ["x-dead-letter-exchange"] = "atoo.dlx",
                ["x-dead-letter-routing-key"] = queue,
                // Dans atoo-infra, c'est une politique (« limite-de-livraisons ») ; même effet.
                ["x-delivery-limit"] = 5,
            });
            await channel.QueueDeclareAsync($"{queue}.dlq", durable: true, exclusive: false, autoDelete: false,
                new Dictionary<string, object?> { ["x-queue-type"] = "quorum" });
            await channel.QueueBindAsync($"{queue}.dlq", "atoo.dlx", queue);
        }
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    public Task<IConnection> ConnectAsync() => new ConnectionFactory
    {
        HostName = _container.Hostname,
        Port = _container.GetMappedPublicPort(5672),
        UserName = "communication",
        Password = Password,
    }.CreateConnectionAsync();

    /// <summary>Réglages qui branchent le service sur ce RabbitMQ.</summary>
    public Dictionary<string, string> Settings() => new()
    {
        ["RabbitMq:Enabled"] = "true",
        ["RabbitMq:Host"] = _container.Hostname,
        ["RabbitMq:Port"] = _container.GetMappedPublicPort(5672).ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["RabbitMq:VirtualHost"] = "/",
        ["RabbitMq:Password"] = Password,
    };
}

[Collection(PostgresTestGroup.Name)]
public sealed class RabbitMqWiringTests(PostgresFixture database, RabbitMqFixture rabbit) : IClassFixture<RabbitMqFixture>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Des_droits_publies_dans_la_file_ouvrent_les_appels_puis_le_message_est_retire()
    {
        using var api = new CallsApi(database, rabbit.Settings());
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        using var staff = api.ClientFor(TestTokens.Employee(hotelPublicId: null, subject: person.ToString()).Token);
        staff.DefaultRequestHeaders.Add("X-Establishment-Id", hotel.ToString());

        await PublishAsync(Encoding.UTF8.GetBytes(TestMessages.Envelope("staff.access.updated",
            TestMessages.StaffAccess(hotel, person, ["calls.answer"]))));

        await EventuallyAsync(async () => (await staff.GetAsync($"{CallEndpoints.Prefix}/hotel/calls")).StatusCode == HttpStatusCode.OK);
        await EventuallyAsync(async () => await CountAsync(RabbitMqFixture.Queue) == 0);
        Assert.Equal(0u, await CountAsync($"{RabbitMqFixture.Queue}.dlq"));
    }

    [Fact]
    public async Task Un_message_inutilisable_part_tout_de_suite_en_file_d_erreur_intact()
    {
        using var api = new CallsApi(database, rabbit.Settings());
        _ = api.Services; // démarre le service, donc sa lecture de la file
        var garbage = Encoding.UTF8.GetBytes("{\"pas\":\"une enveloppe\"}");

        await PublishAsync(garbage);

        await EventuallyAsync(async () => await CountAsync($"{RabbitMqFixture.Queue}.dlq") >= 1);
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        var parked = await channel.BasicGetAsync($"{RabbitMqFixture.Queue}.dlq", autoAck: true);
        // Intact, pour que l'équipe puisse l'examiner et le rejouer.
        Assert.Equal(garbage, parked!.Body.ToArray());
    }

    [Fact]
    public async Task Une_reservation_confirmee_publiee_dans_sa_file_ouvre_la_conversation_du_voyageur()
    {
        using var api = new CallsApi(database, rabbit.Settings());
        var (reservation, hotel, guest) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var reference = $"R-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        using var client = api.ClientFor(TestTokens.Client(guest.ToString()));

        await PublishAsync(Encoding.UTF8.GetBytes(TestMessages.Envelope("reservation.confirmed",
            TestMessages.Confirmed(reservation, reference, hotel, guest, today, today.AddDays(2)))), RabbitMqFixture.ReservationQueue);

        await EventuallyAsync(async () =>
            (await client.GetAsync($"{CallEndpoints.Prefix}/client/stays/{reference}/conversation")).StatusCode == HttpStatusCode.OK);
        await EventuallyAsync(async () => await CountAsync(RabbitMqFixture.ReservationQueue) == 0);
        Assert.Equal(0u, await CountAsync($"{RabbitMqFixture.ReservationQueue}.dlq"));
    }

    private async Task PublishAsync(byte[] body, string queue = RabbitMqFixture.Queue)
    {
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        await channel.BasicPublishAsync(string.Empty, queue, mandatory: true,
            new BasicProperties { Persistent = true, ContentType = "application/json" }, body);
    }

    private async Task<uint> CountAsync(string queue)
    {
        await using var connection = await rabbit.ConnectAsync();
        await using var channel = await connection.CreateChannelAsync();
        return await channel.MessageCountAsync(queue);
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "La condition n'est pas devenue vraie à temps.");
            await Task.Delay(200);
        }
    }
}
