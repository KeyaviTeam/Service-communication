using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Messaging.Application;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Messaging.Realtime;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;

namespace Atoo.Communication.Tests.Support;

/// <summary>
/// Le vrai service, branché sur un vrai PostgreSQL, avec quatre doublures
/// seulement : le service Réservation (<see cref="FakeStays"/>), l'envoi
/// temps réel (<see cref="RecordingNotifier"/>, <see cref="RecordingMessages"/>),
/// les notifications push (<see cref="RecordingMessages"/>) et l'horloge,
/// qu'on avance à la main. Le minuteur aussi se déclenche à la main
/// (<see cref="RunTimersAsync"/>).
/// </summary>
public sealed class CallsApi(PostgresFixture database) : CommunicationApiFactory
{
    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);
    public FakeStays Stays { get; } = new();
    public RecordingNotifier Notifier { get; } = new();
    public RecordingMessages Messages { get; } = new();

    protected override string ConnectionString => database.ConnectionString;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStayDirectory>();
            services.AddSingleton<IStayDirectory>(Stays);
            services.RemoveAll<ICallNotifier>();
            services.AddSingleton<ICallNotifier>(Notifier);
            services.RemoveAll<IMessageNotifier>();
            services.AddSingleton<IMessageNotifier>(Messages);
            services.RemoveAll<IMessagePush>();
            services.AddSingleton<IMessagePush>(Messages);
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

    public HttpClient ClientFor(string token)
    {
        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return http;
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

    /// <summary>Le champ <c>code</c> d'une réponse <c>problem+json</c>.</summary>
    public static async Task<string?> ProblemCodeAsync(this HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }
}

/// <summary>
/// Doublure du service Réservation, qui se comporte comme lui : une
/// réservation n'est rendue qu'au voyageur à qui elle appartient (lu dans
/// le jeton transmis).
/// </summary>
public sealed class FakeStays : IStayDirectory
{
    private readonly ConcurrentDictionary<string, (Guid Owner, StayContext Stay)> _stays = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Jetons reçus : on vérifie que c'est bien celui du voyageur qui est transmis.</summary>
    public ConcurrentBag<string> ReceivedTokens { get; } = [];

    public bool IsDown { get; set; }

    public void Add(Guid owner, StayContext stay) => _stays[stay.Reference] = (owner, stay);

    public Task<StayContext?> FindForGuestAsync(string reference, string guestAccessToken, CancellationToken cancellationToken)
    {
        ReceivedTokens.Add(guestAccessToken);
        if (IsDown)
        {
            throw new RuleException(RuleCode.ReservationServiceUnavailable, "Service Réservation coupé (test).");
        }

        var caller = Guid.Parse(new JsonWebToken(guestAccessToken).Subject);
        return Task.FromResult(_stays.TryGetValue(reference, out var found) && found.Owner == caller ? found.Stay : null);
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
