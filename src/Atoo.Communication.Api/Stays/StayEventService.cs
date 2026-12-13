using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Api.Stays;

/// <summary>Contenu utile de <c>reservation.confirmed</c>.</summary>
public sealed record ReservationConfirmed(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? GuestId, string? GuestName,
    DateOnly CheckIn, DateOnly CheckOut, DateTimeOffset ConfirmedAt, DateTimeOffset OccurredAt);

/// <summary>Contenu utile de <c>stay.checked_in</c>.</summary>
public sealed record StayCheckedIn(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? GuestId,
    IReadOnlyList<string> Rooms, DateTimeOffset CheckedInAt, DateOnly CheckOut);

/// <summary>Contenu utile de <c>stay.checked_out</c>.</summary>
public sealed record StayCheckedOut(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? GuestId, DateTimeOffset CheckedOutAt);

/// <summary>Contenu utile de <c>stay.departure_passed</c> : l'heure de départ est passée sans départ enregistré.</summary>
public sealed record StayDeparturePassed(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? GuestId, DateTimeOffset DepartureAt);

/// <summary>Contenu utile de <c>stay.extended</c> : nouvelle date et nouvelle heure de départ.</summary>
public sealed record StayExtended(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? GuestId, DateOnly CheckOut, DateTimeOffset DepartureAt);

/// <summary>
/// Contenu utile de <c>reservation.cancelled</c>, <c>rejected</c> ou
/// <c>expired</c>. Les dates ne sont connues que pour les deux derniers.
/// </summary>
public sealed record ReservationClosed(
    Guid ReservationId, string Reference, Guid EstablishmentId, Guid? GuestId,
    DateOnly? CheckIn, DateOnly? CheckOut, DateTimeOffset ClosedAt);

/// <summary>Section de configuration <c>Stays</c>.</summary>
public sealed class StayOptions
{
    public const string SectionName = "Stays";

    /// <summary>
    /// Fuseau des hôtels, pour juger « aujourd'hui » chez eux. Aucun message
    /// ne le donne encore : tous les hôtels sont en Côte d'Ivoire.
    /// </summary>
    public string DefaultTimeZone { get; set; } = "Africa/Abidjan";

    internal bool IsValid() => TimeZoneInfo.TryFindSystemTimeZoneById(DefaultTimeZone, out _);

    internal TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById(DefaultTimeZone);
}

/// <summary>Tient à jour la table <c>stays</c> d'après les messages d'Hébergement.</summary>
/// <remarks>
/// Tout est vérifié AVANT d'écrire : une erreur de contenu lève
/// <see cref="ArgumentException"/>, que le traitement des messages envoie en
/// file d'erreur. Appelé dans la transaction du traitement : rien n'est
/// enregistré si le message échoue.
/// </remarks>
public sealed class StayEventService(CommunicationDbContext db, IOptions<StayOptions> options)
{
    public const int MaxRooms = 20;
    public const int RoomCodeMaxLength = 20;

    public async Task ApplyAsync(ReservationConfirmed confirmed, CancellationToken ct)
    {
        CheckDates(confirmed.CheckIn, confirmed.CheckOut);
        var stay = await FindOrOpenAsync(
            confirmed.ReservationId, confirmed.Reference, confirmed.EstablishmentId, confirmed.GuestId,
            confirmed.CheckIn, confirmed.CheckOut, ct);
        stay.Confirm(confirmed.GuestId, NameOf(confirmed.GuestName), confirmed.CheckIn, confirmed.CheckOut,
            confirmed.ConfirmedAt, confirmed.OccurredAt);
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyAsync(StayCheckedIn arrival, CancellationToken ct)
    {
        var rooms = RoomsOf(arrival.Rooms);
        var arrivedOn = HotelDate(arrival.CheckedInAt);
        CheckDates(arrivedOn, arrival.CheckOut);
        // Inconnue jusqu'ici (confirmation pas encore reçue) : on part du jour d'arrivée.
        var stay = await FindOrOpenAsync(
            arrival.ReservationId, arrival.Reference, arrival.EstablishmentId, arrival.GuestId, arrivedOn, arrival.CheckOut, ct);
        // Vérifié ici plutôt que laissé à la contrainte de la base : un refus
        // de la base serait pris pour une panne et rejoué sans fin.
        CheckDates(stay.CheckIn, arrival.CheckOut);
        stay.CheckInAt(arrival.GuestId, rooms, arrival.CheckedInAt, arrival.CheckOut);
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyAsync(StayCheckedOut departure, CancellationToken ct)
    {
        var leftOn = HotelDate(departure.CheckedOutAt);
        var stay = await FindOrOpenAsync(
            departure.ReservationId, departure.Reference, departure.EstablishmentId, departure.GuestId, leftOn, leftOn, ct);
        stay.CheckOutAt(departure.GuestId, departure.CheckedOutAt);
        // Reparti : le voyageur ne peut plus écrire à l'hôtel (l'hôtel, lui, le peut encore).
        await FollowConversationAsync(stay, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyAsync(StayDeparturePassed passed, CancellationToken ct)
    {
        // Réservation inconnue ici (jamais confirmée pour ce service) : rien à
        // fermer. Le message est noté comme traité, sans créer de séjour.
        var stay = await FindKnownAsync(passed.ReservationId, passed.Reference, passed.EstablishmentId, passed.GuestId, ct);
        if (stay is null)
        {
            return;
        }
        stay.DeparturePassed(passed.GuestId, passed.DepartureAt);
        await FollowConversationAsync(stay, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyAsync(StayExtended extended, CancellationToken ct)
    {
        var stay = await FindKnownAsync(extended.ReservationId, extended.Reference, extended.EstablishmentId, extended.GuestId, ct);
        if (stay is null)
        {
            return;
        }
        // Vérifié ici plutôt que laissé à la contrainte de la base (voir l'arrivée).
        CheckDates(stay.CheckIn, extended.CheckOut);
        stay.Extend(extended.GuestId, extended.CheckOut, extended.DepartureAt);
        await FollowConversationAsync(stay, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task ApplyAsync(ReservationClosed closed, CancellationToken ct)
    {
        // Sans dates (annulation) : le jour de fermeture tient lieu de dates,
        // remplacé par celles de la confirmation si elle arrive en retard.
        var closedOn = HotelDate(closed.ClosedAt);
        var (checkIn, checkOut) = (closed.CheckIn ?? closedOn, closed.CheckOut ?? closed.CheckIn ?? closedOn);
        CheckDates(checkIn, checkOut);
        var stay = await FindOrOpenAsync(
            closed.ReservationId, closed.Reference, closed.EstablishmentId, closed.GuestId, checkIn, checkOut, ct);
        stay.Close(closed.ClosedAt);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Le séjour connu, ou un nouveau si c'est le premier message pour cette réservation.</summary>
    private async Task<Stay> FindOrOpenAsync(
        Guid reservationId, string reference, Guid establishmentId, Guid? guestId, DateOnly checkIn, DateOnly checkOut, CancellationToken ct)
    {
        var stay = await FindKnownAsync(reservationId, reference, establishmentId, guestId, ct);
        if (stay is null)
        {
            // Une référence désigne une seule réservation. Une autre
            // réservation qui la reprend est un message faux : file d'erreur
            // (sinon l'index unique ferait échouer le message en boucle).
            var key = StayReference.Key(reference);
            if (await db.Stays.AnyAsync(s => s.Reference == key, ct))
            {
                throw new ArgumentException("reference déjà portée par une autre réservation.");
            }
            stay = Stay.Open(reservationId, reference, establishmentId, guestId, checkIn, checkOut);
            db.Stays.Add(stay);
        }
        return stay;
    }

    /// <summary>
    /// Le séjour connu, ou <c>null</c> : un départ passé ou une prolongation
    /// ne crée jamais de séjour (ils ne disent ni l'arrivée ni le nom). Le
    /// contenu est vérifié comme pour les autres messages.
    /// </summary>
    private async Task<Stay?> FindKnownAsync(Guid reservationId, string reference, Guid establishmentId, Guid? guestId, CancellationToken ct)
    {
        if (reservationId == Guid.Empty || establishmentId == Guid.Empty || guestId == Guid.Empty)
        {
            throw new ArgumentException("reservationId, establishmentId ou clientSubject vide.");
        }
        if (!StayReference.IsValid(reference))
        {
            throw new ArgumentException("reference hors format.");
        }
        var stay = await db.Stays.SingleOrDefaultAsync(s => s.ReservationId == reservationId, ct);
        // Même réservation, autre hôtel ou autre référence : le message ment.
        // On ne déplace jamais un séjour (et ses appels, sa conversation) vers un autre hôtel.
        return stay is null || stay.Matches(reference, establishmentId)
            ? stay
            : throw new ArgumentException("reference ou establishmentId différent du séjour connu.");
    }

    /// <summary>
    /// La conversation du séjour, si le voyageur l'a déjà ouverte, suit la
    /// nouvelle fin du contact : sa liste de conversations dit tout de suite
    /// s'il peut encore écrire, sans attendre qu'il rouvre l'écran.
    /// </summary>
    private async Task FollowConversationAsync(Stay stay, CancellationToken ct)
    {
        var conversation = await db.Conversations.SingleOrDefaultAsync(
            c => c.Kind == ConversationKind.Stay && c.ReservationReference == stay.Reference, ct);
        conversation?.FollowStay(stay.CheckOut, stay.GuestContactEndsAt, options.Value.TimeZone);
    }

    /// <summary>Le jour, à l'hôtel, d'un instant donné.</summary>
    private DateOnly HotelDate(DateTimeOffset instant) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, options.Value.TimeZone).DateTime);

    private static void CheckDates(DateOnly checkIn, DateOnly checkOut)
    {
        if (checkOut < checkIn)
        {
            throw new ArgumentException("checkOut avant checkIn.");
        }
    }

    /// <summary>« 101, 102 » : les numéros affichés, vérifiés (au moins un, courts, sans doublon).</summary>
    private static string RoomsOf(IReadOnlyList<string> codes)
    {
        var cleaned = codes.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (cleaned.Count == 0 || cleaned.Count > MaxRooms || cleaned.Any(c => c.Length > RoomCodeMaxLength))
        {
            throw new ArgumentException($"rooms : de 1 à {MaxRooms} numéros de {RoomCodeMaxLength} caractères au plus.");
        }
        return string.Join(", ", cleaned);
    }

    /// <summary>Nom facultatif : vide devient absent ; trop long est coupé (c'est un affichage, pas une donnée de référence).</summary>
    private static string? NameOf(string? name)
    {
        var text = name?.Trim();
        return string.IsNullOrEmpty(text) ? null : text.Length <= Stay.GuestNameMaxLength ? text : text[..Stay.GuestNameMaxLength];
    }
}
