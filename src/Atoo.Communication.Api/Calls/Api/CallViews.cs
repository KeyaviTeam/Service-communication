using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Media;

namespace Atoo.Communication.Api.Calls.Api;

// Ce que l'API renvoie et reçoit. On ne renvoie jamais une entité de la base
// telle quelle : chaque vue choisit ses champs, pour qu'un ajout en base ne
// fuite pas par accident dans une réponse.

/// <summary>
/// Un appel vu par le voyageur. Aucun identifiant d'employé : le voyageur
/// parle à « la réception », pas à une personne qu'on pourrait cibler.
/// </summary>
public sealed record GuestCallView(
    Guid Id,
    CallStatus Status,
    string ReservationReference,
    DateTimeOffset CreatedAt,
    DateTimeOffset RingDeadline,
    DateTimeOffset? AnsweredAt,
    DateTimeOffset? EndedAt,
    CallEndReason? EndReason)
{
    public static GuestCallView From(GuestCall call) => new(
        call.Id, call.Status, call.ReservationReference, call.CreatedAt,
        call.RingDeadline, call.AnsweredAt, call.EndedAt, call.EndReason);
}

/// <summary>Réponse au lancement d'un appel : l'appel et l'accès à la voix.</summary>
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
    IReadOnlyList<RingView> Rings)
{
    public static HotelCallView From(GuestCall call) => new(
        call.Id, call.Status, call.Stage, call.LineId, call.ReservationReference, call.CallerName, call.RoomNumber,
        call.CreatedAt, call.RingDeadline, call.AnsweredAt, call.AnsweredBy, call.EndedAt, call.EndReason,
        call.CallbackClaimedBy, call.CallbackClaimedAt, call.CallbackDoneAt,
        [.. call.Rings.Select(r => new RingView(r.EmployeeId, r.Stage, r.RungAt, r.DeclinedAt))]);
}

/// <summary>Réponse au décroché : l'appel et l'accès à la voix.</summary>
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
