using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Calls.Agent;

/// <summary>
/// Corps envoyé par LiveKit en fin d'appel (Agent Builder › Summary endpoint).
/// Seuls les champs utiles sont lus ; <c>summary</c> est le texte produit par
/// l'agent selon ses « summary instructions » (un JSON, parfois entouré de ```).
/// </summary>
public sealed record AgentSummaryPayload(
    [property: JsonPropertyName("job_id")] string? JobId,
    [property: JsonPropertyName("room")] string? Room,
    [property: JsonPropertyName("summary")] string? Summary);

/// <summary>Résumé vérifié et borné, tel qu'il est gardé et montré dans Business.</summary>
public sealed record AgentSummary(
    [property: JsonPropertyName("language")] string? Language,
    [property: JsonPropertyName("requests")] IReadOnlyList<AgentRequest> Requests,
    [property: JsonPropertyName("messages")] IReadOnlyList<AgentMessage> Messages,
    [property: JsonPropertyName("questions")] IReadOnlyList<string> Questions,
    [property: JsonPropertyName("unreadable")] string? Unreadable)
{
    /// <summary>Un message pour la réception, ou un résumé illisible : un humain doit rappeler ou relire.</summary>
    [JsonIgnore]
    public bool NeedsCallback => Messages.Count > 0 || Unreadable is not null;
}

/// <summary>Un message laissé pour la réception.</summary>
public sealed record AgentMessage(
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("callback")] bool Callback);

/// <summary>
/// Reçoit le résumé de fin d'appel : termine l'appel, le met « à rappeler »
/// si le voyageur a laissé un message, et crée ses demandes dans Services du séjour.
/// </summary>
/// <remarks>
/// <para>
/// <b>Qui peut appeler.</b> La route est ouverte sans jeton Keycloak (LiveKit
/// n'en a pas) ; seule la clé partagée l'ouvre, vérifiée avant toute lecture
/// en base. Un tiers sans la clé n'apprend rien : même réponse pour « mauvaise
/// clé » que pour « option fermée ».
/// </para>
/// <para>
/// <b>Ce que le texte peut faire.</b> Le résumé vient d'un modèle de langage
/// qui a écouté le voyageur : tout y est traité comme une donnée. Catégories
/// limitées à une liste fermée, nombre et longueur des éléments bornés.
/// </para>
/// </remarks>
public sealed partial class AgentSummaryService(
    CommunicationDbContext db,
    IStayServicesClient stayServices,
    AgentHandOff agent,
    ICallNotifier notifier,
    TimeProvider clock,
    ILogger<AgentSummaryService> logger)
{
    /// <summary>
    /// Liste fermée. <c>INCIDENT</c> (panne, dégât) n'est pas une demande de
    /// Conciergerie : il est gardé dans le résumé et Business le fait signaler
    /// à la maintenance par la réception (l'IA ne crée pas de ticket elle-même).
    /// </summary>
    private static readonly string[] Categories = ["HOUSEKEEPING", "ROOM_SERVICE", "ASSISTANCE", IncidentCategory];

    internal const string IncidentCategory = "INCIDENT";

    private const int MaxItems = 5;
    private const int MaxQuestions = 10;
    private const int DetailsMaxLength = 500;
    private const int QuestionMaxLength = 200;
    private const int UnreadableMaxLength = 1500;

    private static readonly JsonSerializerOptions Lenient = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    /// <returns>Faux si l'appel n'existe pas ou n'a pas été pris par l'agent (réponse 404).</returns>
    public async Task<bool> RecordAsync(AgentSummaryPayload payload, CancellationToken ct)
    {
        var jobId = payload.JobId;
        if (!Guid.TryParse(payload.Room, out var callId) || string.IsNullOrWhiteSpace(jobId) || jobId.Length > 100)
        {
            return false;
        }

        var summary = Parse(payload.Summary);
        var json = JsonSerializer.Serialize(summary);
        if (json.Length > GuestCall.AgentSummaryMaxLength)
        {
            // Bornes déjà posées élément par élément ; ceinture et bretelles.
            summary = summary with { Questions = [], Unreadable = null };
            json = JsonSerializer.Serialize(summary);
        }

        var (call, wasOngoing) = await ConflictRetry.RunAsync(db, async () =>
        {
            var call = await db.GuestCalls.SingleOrDefaultAsync(c => c.Id == callId, ct);
            if (call is null || !call.AnsweredByAgent)
            {
                return (null, false);
            }
            var wasOngoing = call.Status == CallStatus.Answered;
            try
            {
                call.RecordAgentSummary(jobId, json, summary.NeedsCallback, clock.GetUtcNow());
            }
            catch (RuleException rule) when (rule.Code == RuleCode.CallNotFound)
            {
                // Second résumé d'une autre session : refusé, le premier reste.
                return (null, false);
            }
            await db.SaveChangesAsync(ct);
            return ((GuestCall?)call, wasOngoing);
        });
        if (call is null)
        {
            return false;
        }

        if (wasOngoing)
        {
            await notifier.EndedAsync(call);
            await agent.CloseRoomAsync(call);
        }

        // Toujours à partir du résumé GARDÉ : un renvoi du même résumé refait
        // les demandes manquées, sans doublon (identifiant stable par demande).
        var kept = JsonSerializer.Deserialize<AgentSummary>(call.AgentSummaryJson!)!;
        for (var index = 0; index < kept.Requests.Count; index++)
        {
            // Un incident reste dans le résumé, pour la réception : pas de demande de Conciergerie.
            // (Le rang garde sa place : les identifiants des autres demandes ne changent pas.)
            if (kept.Requests[index].Category == IncidentCategory)
            {
                continue;
            }
            var created = await stayServices.SubmitRequestAsync(
                call.ReservationReference, call.CallerId, RequestId(call.Id, index), kept.Requests[index], ct);
            if (!created)
            {
                LogRequestNotCreated(logger, call.Id, index);
            }
        }
        return true;
    }

    /// <summary>
    /// Lit le texte de l'agent. Illisible : gardé tel quel (tronqué) pour
    /// qu'un humain le relise, et l'appel passe « à rappeler ».
    /// </summary>
    internal static AgentSummary Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new AgentSummary(null, [], [], [], "(résumé vide)");
        }

        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        RawSummary? raw = null;
        if (start >= 0 && end > start)
        {
            try
            {
                raw = JsonSerializer.Deserialize<RawSummary>(text[start..(end + 1)], Lenient);
            }
            catch (JsonException)
            {
                raw = null;
            }
        }
        if (raw is null)
        {
            return new AgentSummary(null, [], [], [], Cut(text, UnreadableMaxLength));
        }

        var requests = (raw.Requests ?? [])
            .Where(r => r is not null && Categories.Contains(r.Category?.Trim().ToUpperInvariant()) && !string.IsNullOrWhiteSpace(r.Details))
            .Take(MaxItems)
            .Select(r => new AgentRequest(r!.Category!.Trim().ToUpperInvariant(), Cut(r.Details!, DetailsMaxLength)))
            .ToList();
        var messages = (raw.Messages ?? [])
            .Where(m => m is not null && !string.IsNullOrWhiteSpace(m.Subject))
            .Take(MaxItems)
            .Select(m => new AgentMessage(Cut(m!.Subject!, DetailsMaxLength), m.Callback ?? false))
            .ToList();
        var questions = (raw.Questions ?? [])
            .Where(q => !string.IsNullOrWhiteSpace(q))
            .Take(MaxQuestions)
            .Select(q => Cut(q!, QuestionMaxLength))
            .ToList();
        var language = raw.Language is { Length: > 0 and <= 20 } l ? l.Trim() : null;
        return new AgentSummary(language, requests, messages, questions, null);
    }

    /// <summary>Identifiant stable d'une demande : le même appel et le même rang donnent toujours le même.</summary>
    internal static Guid RequestId(Guid callId, int index)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"agent-request:{callId}:{index}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    private static string Cut(string value, int max)
    {
        var clean = value.Trim();
        return clean.Length <= max ? clean : clean[..max];
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Réceptionniste : demande {Index} de l'appel {CallId} non créée dans Services du séjour ; elle reste dans le résumé.")]
    private static partial void LogRequestNotCreated(ILogger logger, Guid callId, int index);

    private sealed record RawSummary(string? Language, List<RawRequest?>? Requests, List<RawMessage?>? Messages, List<string?>? Questions);

    private sealed record RawRequest(string? Category, string? Details);

    private sealed record RawMessage(string? Subject, bool? Callback);
}
