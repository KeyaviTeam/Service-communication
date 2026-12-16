using Atoo.Communication.Api.Calls.Domain;

namespace Atoo.Communication.Api.Calls.Realtime;

/// <summary>Noms des événements, tels que les applications les écoutent (contrat, §5).</summary>
public static class CallEvents
{
    public const string Ringing = "CallRinging";
    public const string StopRinging = "CallStopRinging";
    public const string Answered = "CallAnswered";
    public const string Ended = "CallEnded";
    public const string Missed = "CallMissed";

    /// <summary>Vers le voyageur : la réception le rappelle (son téléphone sonne).</summary>
    public const string Incoming = "CallIncoming";
}

/// <summary>
/// Ce qui s'affiche sur le téléphone du voyageur qui sonne. Aucun nom
/// d'employé : c'est « la réception » qui appelle.
/// </summary>
/// <param name="HotelName">Nom de l'hôtel, s'il était connu ; sinon l'appli prend celui de la réservation.</param>
/// <param name="RingDeadline">Fin de la sonnerie.</param>
public sealed record IncomingCallEvent(
    Guid CallId,
    string? HotelName,
    string ReservationReference,
    DateTimeOffset RingDeadline);

/// <summary>Ce qui s'affiche sur le poste qui sonne.</summary>
public sealed record RingingEvent(
    Guid CallId,
    string LineName,
    string GuestName,
    string? RoomNumber,
    string ReservationReference,
    DateTimeOffset RingDeadline);

/// <summary>Événement simple sur un appel : identifiant et nouvel état.</summary>
public sealed record CallStateEvent(Guid CallId, CallStatus Status);
