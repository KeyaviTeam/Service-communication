using System.Text.Json;
using Atoo.Communication.Api.Staff;
using Atoo.Communication.Api.Stays;

namespace Atoo.Communication.Api.Events;

// Le contenu (« data ») des messages que le service reçoit, d'après
// atoo-contracts. Seuls les champs UTILES ici sont lus ; les autres sont
// ignorés (règle 6 des contrats : un champ inconnu ne fait jamais échouer).
//
// Chaque message est VÉRIFIÉ avant de toucher à la base : un autre service
// peut avoir un bogue ; celui-ci ne doit pas l'enregistrer.

/// <summary>Lecture et vérification du contenu des messages.</summary>
internal static class MessageData
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Un champ du contrat marqué non nul qui arrive à null : message invalide.
        RespectNullableAnnotations = true,
        // Un champ du contrat absent : message invalide (règle 5 : tous les champs sont toujours envoyés).
        RespectRequiredConstructorParameters = true,
    };

    public static T Read<T>(MessageEnvelope envelope)
    {
        try
        {
            return envelope.Data.Deserialize<T>(Json) ?? throw new InvalidMessageException("data vide.");
        }
        catch (JsonException error)
        {
            // Le message de JsonException cite le champ fautif, jamais sa valeur.
            throw new InvalidMessageException($"data illisible pour {envelope.Type} : {error.Path}", error);
        }
    }

    public static Guid Id(Guid value, string field) =>
        value != Guid.Empty ? value : throw new InvalidMessageException($"{field} vide.");
}

/// <summary><c>staff.access.updated</c> v1 : l'état complet des droits d'une personne sur un hôtel.</summary>
internal sealed record StaffAccessUpdatedV1(Guid EstablishmentId, Guid Subject, bool Owner, string[] Permissions, bool Revoked, long Revision)
{
    public StaffAccessUpdate ToFact() =>
        new(MessageData.Id(EstablishmentId, "establishmentId"), MessageData.Id(Subject, "subject"), Owner, Permissions, Revoked, Revision);
}

// ------------------------------------------------------------ Réservations
// Exchange atoo.reservation, file communication.reservation-events. Seuls les
// champs utiles ici sont déclarés : ni contact complet, ni montants.

/// <summary>Le contact de la réservation : seul son nom est lu.</summary>
internal sealed record ReservationContactV1(string? Name);

/// <summary><c>reservation.confirmed</c> v1 : réservation acceptée et payée selon ses règles.</summary>
internal sealed record ReservationConfirmedV1(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? ClientSubject,
    DateOnly CheckIn,
    DateOnly CheckOut,
    DateTimeOffset ConfirmedAt,
    ReservationContactV1 Contact)
{
    public ReservationConfirmed ToFact(MessageEnvelope envelope) =>
        new(ReservationId, Reference, EstablishmentId, ClientSubject, Contact.Name, CheckIn, CheckOut, ConfirmedAt, envelope.OccurredAt);
}

/// <summary>Une chambre attribuée à l'arrivée : seul son numéro affiché est lu.</summary>
internal sealed record StayRoomV1(string Code);

/// <summary><c>stay.checked_in</c> v1 : le voyageur est arrivé.</summary>
internal sealed record StayCheckedInV1(
    Guid ReservationId,
    string Reference,
    Guid EstablishmentId,
    Guid? ClientSubject,
    DateTimeOffset CheckedInAt,
    DateOnly CheckOut,
    StayRoomV1[] Rooms)
{
    public StayCheckedIn ToFact() =>
        new(ReservationId, Reference, EstablishmentId, ClientSubject, [.. Rooms.Select(r => r.Code)], CheckedInAt, CheckOut);
}

/// <summary><c>stay.checked_out</c> v1 : le voyageur est parti.</summary>
internal sealed record StayCheckedOutV1(Guid ReservationId, string Reference, Guid EstablishmentId, Guid? ClientSubject, DateTimeOffset CheckedOutAt)
{
    public StayCheckedOut ToFact() => new(ReservationId, Reference, EstablishmentId, ClientSubject, CheckedOutAt);
}

/// <summary>
/// <c>stay.departure_passed</c> v1 : l'heure de départ est passée sans départ
/// enregistré. Le voyageur ne peut plus appeler ni écrire à l'hôtel.
/// </summary>
internal sealed record StayDeparturePassedV1(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? ClientSubject, DateTimeOffset DepartureAt)
{
    public StayDeparturePassed ToFact() => new(ReservationId, Reference, EstablishmentId, ClientSubject, DepartureAt);
}

/// <summary>
/// <c>stay.extended</c> v1 : départ tardif ou nuits de plus. Seules la date et
/// l'heure de départ sont lues (ni nuits ni montants).
/// </summary>
internal sealed record StayExtendedV1(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? ClientSubject, DateOnly CheckOut, DateTimeOffset DepartureAt)
{
    public StayExtended ToFact() => new(ReservationId, Reference, EstablishmentId, ClientSubject, CheckOut, DepartureAt);
}

/// <summary><c>reservation.cancelled</c> v1 : annulée (par le voyageur, l'hôtel ou ATOO).</summary>
internal sealed record ReservationCancelledV1(Guid ReservationId, string Reference, Guid EstablishmentId, Guid? ClientSubject, DateTimeOffset CancelledAt)
{
    public ReservationClosed ToFact() => new(ReservationId, Reference, EstablishmentId, ClientSubject, null, null, CancelledAt);
}

/// <summary>
/// <c>reservation.rejected</c> et <c>reservation.expired</c> v1 : jamais
/// confirmée. L'instant n'est pas dans le contenu : c'est celui de l'enveloppe.
/// </summary>
internal sealed record ReservationEndedV1(Guid ReservationId, string Reference, Guid EstablishmentId, Guid? ClientSubject, DateOnly CheckIn, DateOnly CheckOut)
{
    public ReservationClosed ToFact(MessageEnvelope envelope) =>
        new(ReservationId, Reference, EstablishmentId, ClientSubject, CheckIn, CheckOut, envelope.OccurredAt);
}
