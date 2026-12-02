namespace Atoo.Communication.Api.Calls.Domain;

/// <summary>
/// Ce que le service Réservation dit d'un séjour, réduit à ce dont les appels
/// ont besoin. Le service Communication ne stocke pas les réservations : il
/// les lit au moment de l'appel.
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
public sealed record StayContext(
    string Reference,
    Guid EstablishmentId,
    string GuestName,
    string? RoomNumber,
    DateOnly CheckIn,
    DateOnly CheckOut,
    bool IsActive,
    TimeZoneInfo HotelTimeZone,
    bool IsCancelled = false);

/// <summary>
/// Période pendant laquelle un voyageur peut appeler son hôtel.
/// </summary>
public static class ContactWindow
{
    /// <summary>On peut appeler à partir de 3 jours avant l'arrivée.</summary>
    public const int DaysBeforeArrival = 3;

    /// <summary>
    /// Ouverte de 3 jours avant l'arrivée jusqu'à la fin du jour de départ,
    /// en heure locale de l'hôtel, pour une réservation active.
    /// </summary>
    public static bool IsOpen(StayContext stay, DateTimeOffset now)
    {
        if (!stay.IsActive)
        {
            return false;
        }

        // « Aujourd'hui » se juge à l'hôtel, pas sur le serveur : à 23 h à
        // Abidjan, un serveur réglé sur un autre fuseau serait déjà demain.
        var hotelToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, stay.HotelTimeZone).DateTime);

        return hotelToday >= stay.CheckIn.AddDays(-DaysBeforeArrival)
            && hotelToday <= stay.CheckOut;
    }
}
