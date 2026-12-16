namespace Atoo.Communication.Api.Calls.Domain;

/// <summary>
/// Un séjour, réduit à ce dont les appels et les messages ont besoin, lu dans
/// la copie locale <c>stays</c> (voir <see cref="Stays.Stay"/>).
/// </summary>
/// <param name="Reference">Référence publique de la réservation.</param>
/// <param name="EstablishmentId">Identifiant public de l'hôtel.</param>
/// <param name="GuestName">Nom affiché sur le poste qui sonne.</param>
/// <param name="RoomNumber">Chambre attribuée, si elle l'est déjà.</param>
/// <param name="CheckIn">Date d'arrivée (heure locale de l'hôtel).</param>
/// <param name="CheckOut">Date de départ (heure locale de l'hôtel).</param>
/// <param name="IsActive">Réservation confirmée : on peut appeler l'hôtel.</param>
/// <param name="HotelTimeZone">Fuseau de l'hôtel, pour juger « aujourd'hui » chez lui.</param>
/// <param name="IsCancelled">Annulée, refusée ou expirée : on ne peut plus écrire à l'hôtel.</param>
/// <param name="GuestContactEndsAt">
/// Heure de départ passée ou départ enregistré (<see cref="Stays.Stay.GuestContactEndsAt"/>) :
/// à partir de là, le voyageur ne peut plus appeler ni écrire à l'hôtel.
/// <c>null</c> : pas encore connue, seule la date de départ compte.
/// </param>
public sealed record StayContext(
    string Reference,
    Guid EstablishmentId,
    string GuestName,
    string? RoomNumber,
    DateOnly CheckIn,
    DateOnly CheckOut,
    bool IsActive,
    TimeZoneInfo HotelTimeZone,
    bool IsCancelled = false,
    DateTimeOffset? GuestContactEndsAt = null);

/// <summary>
/// Période pendant laquelle un voyageur peut appeler son hôtel.
/// </summary>
public static class ContactWindow
{
    /// <summary>On peut appeler à partir de 3 jours avant l'arrivée.</summary>
    public const int DaysBeforeArrival = 3;

    /// <summary>
    /// Ouverte de 3 jours avant l'arrivée jusqu'à la fin du jour de départ,
    /// en heure locale de l'hôtel, pour une réservation active. Fermée plus
    /// tôt dès que l'heure de départ est passée (rouverte par une prolongation,
    /// qui repousse cette heure).
    /// </summary>
    public static bool IsOpen(StayContext stay, DateTimeOffset now)
    {
        if (!stay.IsActive)
        {
            return false;
        }
        if (stay.GuestContactEndsAt is { } endsAt && now >= endsAt)
        {
            return false;
        }

        // « Aujourd'hui » se juge à l'hôtel, pas sur le serveur : à 23 h à
        // Abidjan, un serveur réglé sur un autre fuseau serait déjà demain.
        var hotelToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, stay.HotelTimeZone).DateTime);

        return hotelToday >= stay.CheckIn.AddDays(-DaysBeforeArrival)
            && hotelToday <= stay.CheckOut;
    }

    /// <summary>
    /// Période où l'HÔTEL peut appeler le voyageur dans l'appli depuis sa
    /// réservation : dès la confirmation, tant que le séjour est en cours ou à
    /// venir. Même fin que pour le voyageur (heure de départ passée, départ
    /// enregistré, annulation), mais pas de début : une réservation confirmée
    /// pour dans un mois peut déjà être appelée.
    /// </summary>
    public static bool IsOpenForHotel(StayContext stay, DateTimeOffset now)
    {
        if (!stay.IsActive)
        {
            return false;
        }
        if (stay.GuestContactEndsAt is { } endsAt && now >= endsAt)
        {
            return false;
        }
        var hotelToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, stay.HotelTimeZone).DateTime);
        return hotelToday <= stay.CheckOut;
    }
}
