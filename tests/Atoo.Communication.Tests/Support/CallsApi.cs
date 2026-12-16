using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.Communication.Api.Calls.Agent;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Messaging.Application;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Messaging.Realtime;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Api.Staff;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Atoo.Communication.Tests.Support;

/// <summary>
/// Le vrai service, branché sur un vrai PostgreSQL, avec trois doublures
/// seulement : l'envoi temps réel (<see cref="RecordingNotifier"/>, <see cref="RecordingMessages"/>),
/// les notifications push (<see cref="RecordingMessages"/>) et l'horloge,
/// qu'on avance à la main. Le minuteur aussi se déclenche à la main
/// (<see cref="RunTimersAsync"/>).
/// </summary>
/// <param name="settings">Réglages en plus (par exemple un vrai RabbitMQ) ; appliqués en dernier.</param>
public sealed class CallsApi(PostgresFixture database, IReadOnlyDictionary<string, string>? settings = null) : CommunicationApiFactory
{
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
    public RecordingNotifier Notifier { get; } = new();
    public RecordingMessages Messages { get; } = new();

    /// <summary>LiveKit, Hébergement et Services du séjour vus par le réceptionniste virtuel.</summary>
    public FakeAgent Agent { get; } = new();

    protected override string ConnectionString => database.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICallNotifier>();
            services.AddSingleton<ICallNotifier>(Notifier);
            services.RemoveAll<IMessageNotifier>();
            services.AddSingleton<IMessageNotifier>(Messages);
            services.RemoveAll<IMessagePush>();
            services.AddSingleton<IMessagePush>(Messages);
            services.RemoveAll<IAgentDispatcher>();
            services.AddSingleton<IAgentDispatcher>(Agent);
            services.RemoveAll<IHotelDirectory>();
            services.AddSingleton<IHotelDirectory>(Agent);
            services.RemoveAll<IStayServicesClient>();
            services.AddSingleton<IStayServicesClient>(Agent);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    /// <summary>Un passage du minuteur, comme il en fait un par seconde.</summary>
    public async Task RunTimersAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CallTimeouts>().ProcessDueAsync(CancellationToken.None);
    }

    /// <summary>Client qui porte un jeton de voyageur ou d'agent (ou un jeton quelconque, pour les refus).</summary>
    public HttpClient ClientFor(string token)
    {
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
    }

    /// <summary>
    /// Client d'un employé : son jeton, l'hôtel dans l'en-tête, et ses droits
    /// enregistrés dans le service comme s'ils étaient arrivés par message.
    /// </summary>
    public HttpClient ClientFor(TestStaff staff)
    {
        Grant(staff);
        var http = ClientFor(staff.Token);
        if (staff.Hotel is not null)
        {
            http.DefaultRequestHeaders.Add(StaffHeaders.Establishment, staff.Hotel);
        }
        return http;
    }

    /// <summary>Enregistre les droits d'un employé de test sur son hôtel (s'il en désigne un).</summary>
    public void Grant(TestStaff staff)
    {
        if (staff.Hotel is not null)
        {
            GrantAsync(Guid.Parse(staff.Hotel), staff.Subject, staff.Permissions, staff.IsOwner).GetAwaiter().GetResult();
        }
    }

    /// <summary>Révisions toujours croissantes : chaque état enregistré par un test remplace le précédent.</summary>
    private static long _revision = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Enregistre un état de droits, exactement comme le ferait le message staff.access.updated.</summary>
    public async Task<bool> GrantAsync(Guid hotel, Guid subject, string[] permissions, bool isOwner = false, bool revoked = false, long? revision = null)
    {
        using var scope = Services.CreateScope();
        var access = scope.ServiceProvider.GetRequiredService<StaffAccessService>();
        return await access.ApplyAsync(
            new StaffAccessUpdate(hotel, subject, isOwner, permissions, revoked, revision ?? Interlocked.Increment(ref _revision)),
            CancellationToken.None);
    }

    /// <summary>Remet un message (enveloppe complète) au vrai traitement, comme s'il arrivait de RabbitMQ.</summary>
    public Task<MessageOutcome> PublishAsync(string type, object data, Guid? messageId = null, int version = 1) =>
        PublishAsync(TestMessages.Envelope(type, data, messageId, version));

    /// <summary>Remet un message brut au vrai traitement.</summary>
    public async Task<MessageOutcome> PublishAsync(string json)
    {
        using var scope = Services.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<MessageProcessor>();
        return await processor.ProcessAsync(MessageEnvelope.Parse(System.Text.Encoding.UTF8.GetBytes(json)), CancellationToken.None);
    }
}

/// <summary>Lecture des réponses : les états sont en toutes lettres, comme le contrat l'exige.</summary>
public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task<T> ReadAsync<T>(this HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Options))!;

    /// <summary>Le champ <c>code</c> du corps d'erreur commun.</summary>
    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}

/// <summary>Garde les notifications au lieu de les envoyer, pour vérifier QUI a été prévenu.</summary>
public sealed class RecordingNotifier : ICallNotifier
{
    public sealed record Sent(string Event, Guid CallId, CallStatus Status, IReadOnlyList<Guid> Employees, string? LineName = null);

    public ConcurrentQueue<Sent> All { get; } = new();

    public IEnumerable<Sent> For(Guid callId, string eventName) => All.Where(s => s.CallId == callId && s.Event == eventName);

    public Task RingAsync(GuestCall guestCall, string lineName, IEnumerable<Guid> employees) =>
        Record(CallEvents.Ringing, guestCall, employees, lineName);

    public Task StopRingingAsync(GuestCall guestCall, IEnumerable<Guid> employees) =>
        Record(CallEvents.StopRinging, guestCall, employees);

    public Task AnsweredAsync(GuestCall guestCall) => Record(CallEvents.Answered, guestCall, []);

    public Task EndedAsync(GuestCall guestCall) => Record(CallEvents.Ended, guestCall, []);

    public Task IncomingAsync(GuestCall guestCall) => Record(CallEvents.Incoming, guestCall, []);

    public Task MissedAsync(GuestCall guestCall, IEnumerable<Guid> lineMembers) =>
        Record(CallEvents.Missed, guestCall, lineMembers);

    private Task Record(string name, GuestCall guestCall, IEnumerable<Guid> employees, string? lineName = null)
    {
        All.Enqueue(new Sent(name, guestCall.Id, guestCall.Status, [.. employees], lineName));
        return Task.CompletedTask;
    }
}

/// <summary>Garde les notifications de messages (temps réel et push) pour vérifier qui a été prévenu.</summary>
public sealed class RecordingMessages : IMessageNotifier, IMessagePush
{
    public sealed record Read(Guid ConversationId, ConversationSide Reader, Guid LastReadMessageId);

    public ConcurrentQueue<(Guid ConversationId, Guid MessageId)> Received { get; } = new();
    public ConcurrentQueue<Read> Reads { get; } = new();
    public ConcurrentQueue<MessagePushEvent> Pushes { get; } = new();

    public Task ReceivedAsync(Conversation conversation, Message message)
    {
        Received.Enqueue((conversation.Id, message.Id));
        return Task.CompletedTask;
    }

    public Task ReadAsync(Conversation conversation, ConversationSide reader, Guid lastReadMessageId)
    {
        Reads.Enqueue(new Read(conversation.Id, reader, lastReadMessageId));
        return Task.CompletedTask;
    }

    public Task PublishAsync(MessagePushEvent pushEvent, CancellationToken cancellationToken)
    {
        Pushes.Enqueue(pushEvent);
        return Task.CompletedTask;
    }
}
