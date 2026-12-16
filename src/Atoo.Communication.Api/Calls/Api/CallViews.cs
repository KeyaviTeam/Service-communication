using Atoo.Communication.Api.Calls.Agent;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Media;

namespace Atoo.Communication.Api.Calls.Api;

// Ce que l'API renvoie et reçoit. On ne renvoie jamais une entité de la base
// telle quelle : chaque vue choisit ses champs, pour qu'un ajout en base ne
// fuite pas par accident dans une réponse.

/// <summary>
/// Un appel vu par le voyageur. Aucun identifiant d'employé : le voyageur
/// parle à « la réception », pas à une personne qu'on pourrait cibler.
/// <c>VirtualReceptionist</c> : c'est le réceptionniste virtuel qui répond
/// (l'état reste <c>Answered</c>, connu des applis déjà installées).
/// <c>Transmitted</c> : ce que le réceptionniste virtuel a transmis à l'hôtel,
/// une fois son résumé reçu (quelques secondes après la fin) ; sinon null.
/// </summary>
public sealed record GuestCallView(
    Guid Id,
    CallStatus Status,
    string ReservationReference,
    DateTimeOffset CreatedAt,
    DateTimeOffset RingDeadline,
    DateTimeOffset? AnsweredAt,
    DateTimeOffset? EndedAt,
    CallEndReason? EndReason,
    bool VirtualReceptionist,
    GuestAgentNotes? Transmitted,
    CallDirection Direction,
    string? HotelName)
{
    public static GuestCallView From(GuestCall call) => new(
        call.Id, call.Status, call.ReservationReference, call.CreatedAt,
        call.RingDeadline, call.AnsweredAt, call.EndedAt, call.EndReason, call.AnsweredByAgent,
        GuestAgentNotes.From(call), call.Direction, call.HotelName);
}

/// <summary>
/// Le résumé de l'agent tel que le voyageur le relit : ses propres demandes,
/// messages et questions, en texte. Ni catégorie interne, ni texte illisible
/// (celui-là n'est que pour l'équipe, qui le relit et rappelle).
/// </summary>
public sealed record GuestAgentNotes(
    IReadOnlyList<string> Requests,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string> Questions)
{
    public static GuestAgentNotes? From(GuestCall call)
    {
        if (!call.AnsweredByAgent || call.AgentSummaryJson is null)
        {
            return null;
        }
        var summary = System.Text.Json.JsonSerializer.Deserialize<AgentSummary>(call.AgentSummaryJson);
        return summary is null
            ? null
            : new GuestAgentNotes(
                [.. summary.Requests.Select(r => r.Details)],
                [.. summary.Messages.Select(m => m.Subject)],
                summary.Questions);
    }
}

/// <summary>Réponse au lancement d'un appel (ou au décroché d'un rappel) : l'appel et l'accès à la voix.</summary>
public sealed record StartedCallView(GuestCallView Call, MediaAccess Media);

/// <summary>Réponse à « puis-je appeler ? ». <c>Reason</c> est un code du contrat (§7).</summary>
public sealed record AvailabilityView(bool Available, string? Reason);

/// <summary>Un poste qu'on a fait sonner, et s'il a refusé.</summary>
public sealed record RingView(Guid EmployeeId, RingStage Stage, DateTimeOffset RungAt, DateTimeOffset? DeclinedAt);

/// <summary>Un appel vu par l'hôtel (journal, appels manqués à rappeler).</summary>
public sealed record HotelCallView(
    Guid Id,
    CallStatus Status,
    RingStage Stage,
    Guid LineId,
    string ReservationReference,
    string GuestName,
    string? RoomNumber,
    DateTimeOffset CreatedAt,
    DateTimeOffset RingDeadline,
    DateTimeOffset? AnsweredAt,
    Guid? AnsweredBy,
    DateTimeOffset? EndedAt,
    CallEndReason? EndReason,
    Guid? CallbackClaimedBy,
    DateTimeOffset? CallbackClaimedAt,
    DateTimeOffset? CallbackDoneAt,
    IReadOnlyList<RingView> Rings,
    bool AnsweredByAgent,
    bool CallbackRequested,
    AgentSummary? AgentSummary,
    CallDirection Direction,
    Guid? PlacedBy,
    Guid? CallbackOfCallId)
{
    public static HotelCallView From(GuestCall call) => new(
        call.Id, call.Status, call.Stage, call.LineId, call.ReservationReference, call.CallerName, call.RoomNumber,
        call.CreatedAt, call.RingDeadline, call.AnsweredAt, call.AnsweredBy, call.EndedAt, call.EndReason,
        call.CallbackClaimedBy, call.CallbackClaimedAt, call.CallbackDoneAt,
        [.. call.Rings.Select(r => new RingView(r.EmployeeId, r.Stage, r.RungAt, r.DeclinedAt))],
        call.AnsweredByAgent, call.CallbackRequested,
        call.AgentSummaryJson is null ? null : System.Text.Json.JsonSerializer.Deserialize<AgentSummary>(call.AgentSummaryJson),
        call.Direction, call.PlacedBy, call.CallbackOfCallId);
}

/// <summary>Réponse au décroché, ou au lancement d'un rappel vers le voyageur : l'appel et l'accès à la voix.</summary>
public sealed record AnsweredCallView(HotelCallView Call, MediaAccess Media);

public sealed record LineView(
    Guid Id, string Name, bool IsGuestEntry, int RingTimeoutSeconds, Guid? BackupLineId, IReadOnlyList<Guid> Members)
{
    public static LineView From(CallLine line) => new(
        line.Id, line.Name, line.IsGuestEntry, line.RingTimeoutSeconds, line.BackupLineId,
        [.. line.Members.Select(m => m.EmployeeId)]);
}

/// <summary>Réglages d'une ligne. Délai absent = 25 s.</summary>
public sealed record LineRequest(string? Name, bool IsGuestEntry, int? RingTimeoutSeconds, Guid? BackupLineId);

public sealed record MembersRequest(IReadOnlyList<Guid>? EmployeeIds);

/// <summary>Un poste autorisé. Le secret n'apparaît jamais ici (seulement son empreinte en base).</summary>
public sealed record DeviceView(Guid Id, string Label, DateTimeOffset RegisteredAt, DateTimeOffset? RevokedAt)
{
    public static DeviceView From(CallDevice device) => new(device.Id, device.Label, device.RegisteredAt, device.RevokedAt);
}

public sealed record DeviceRequest(string? Label);

/// <summary>
/// Poste tout juste enregistré : le secret est montré CETTE SEULE FOIS, pour
/// que l'appareil le range dans son stockage sécurisé. Perdu = on révoque et
/// on réenregistre.
/// </summary>
public sealed record RegisteredDeviceView(DeviceView Device, string Secret);

public sealed record DutyView(Guid Id, Guid DeviceId, DateTimeOffset StartedAt, DateTimeOffset LastSeenAt, DateTimeOffset EndsAt)
{
    public static DutyView From(DutySession duty) => new(duty.Id, duty.DeviceId, duty.StartedAt, duty.LastSeenAt, duty.EndsAt);
}

/// <summary>
/// Réglage du réceptionniste virtuel tel que Business l'affiche. Les heures
/// sont au format « HH:mm », heure locale de l'hôtel.
/// </summary>
public sealed record ReceptionistView(
    bool Enabled,
    ReceptionistMode Mode,
    string? TeamOffFrom,
    string? TeamOffUntil,
    string Notes,
    int NotesMaxLength,
    DateTimeOffset UpdatedAt)
{
    public static ReceptionistView From(VirtualReceptionist receptionist) => new(
        receptionist.Enabled, receptionist.Mode,
        receptionist.TeamOffFrom?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        receptionist.TeamOffUntil?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture),
        receptionist.Notes, VirtualReceptionist.NotesMaxLength, receptionist.UpdatedAt);
}

/// <summary>Réglage envoyé par Business. Heures « HH:mm » ; les deux, ou aucune.</summary>
public sealed record ReceptionistRequest(bool Enabled, ReceptionistMode? Mode, string? TeamOffFrom, string? TeamOffUntil, string? Notes);
