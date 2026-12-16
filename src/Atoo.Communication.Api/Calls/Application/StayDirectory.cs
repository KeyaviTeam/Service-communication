using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Persistence;
using Atoo.Communication.Api.Stays;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>Accès aux séjours, lus dans la copie locale <c>stays</c>.</summary>
public interface IStayDirectory
{
    /// <summary>
    /// Contexte d'un séjour confirmé, seulement s'il appartient à ce voyageur.
    /// <c>null</c> si la réservation est inconnue, pas confirmée, ou pas la
    /// sienne : les trois cas sont volontairement confondus.
    /// </summary>
    Task<StayContext?> FindForGuestAsync(Guid guestId, string reference, CancellationToken cancellationToken);

    /// <summary>
    /// Séjour confirmé d'une réservation de CET hôtel, avec le compte du
    /// voyageur (<c>null</c> sans compte Atoo). <c>null</c> si la réservation
    /// est inconnue, pas confirmée, ou d'un autre hôtel : confondus exprès.
    /// </summary>
    Task<(StayContext Stay, Guid? GuestId)?> FindForHotelAsync(Guid hotelId, string reference, CancellationToken cancellationToken);
}

/// <summary>
/// Lecture d'un séjour dans la table <c>stays</c>, tenue à jour par les
/// messages d'Hébergement (<see cref="StayEventService"/>). Plus aucun appel
/// à un autre service : un voyageur peut appeler même si Hébergement est en panne.
/// </summary>
public sealed class DbStayDirectory(CommunicationDbContext db, IOptions<StayOptions> options) : IStayDirectory
{
    /// <summary>Affiché sur le poste qui sonne quand la réservation ne donne pas de nom.</summary>
    public const string UnnamedGuest = "Voyageur";

    public async Task<StayContext?> FindForGuestAsync(Guid guestId, string reference, CancellationToken cancellationToken)
    {
        if (!StayReference.IsValid(reference))
        {
            return null;
        }
        var key = StayReference.Key(reference);
        var stay = await db.Stays.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Reference == key && s.GuestId == guestId, cancellationToken);
        if (stay is null || !stay.IsConfirmed)
        {
            return null;
        }

        return ToContext(stay);
    }

    public async Task<(StayContext Stay, Guid? GuestId)?> FindForHotelAsync(Guid hotelId, string reference, CancellationToken cancellationToken)
    {
        if (!StayReference.IsValid(reference))
        {
            return null;
        }
        var key = StayReference.Key(reference);
        // Filtré par l'hôtel du jeton : la réservation d'un autre hôtel est « introuvable ».
        var stay = await db.Stays.AsNoTracking()
            .SingleOrDefaultAsync(s => s.Reference == key && s.EstablishmentId == hotelId, cancellationToken);
        if (stay is null || !stay.IsConfirmed)
        {
            return null;
        }
        return (ToContext(stay), stay.GuestId);
    }

    private StayContext ToContext(Stay stay) =>
        new(
            stay.Reference,
            stay.EstablishmentId,
            stay.GuestName ?? UnnamedGuest,
            stay.Rooms,
            stay.CheckIn,
            stay.CheckOut,
            stay.IsActive,
            options.Value.TimeZone,
            stay.IsCancelled,
            stay.GuestContactEndsAt);
}

/// <summary>Format des références de réservation acceptées en entrée.</summary>
public static partial class StayReference
{
    /// <summary>
    /// Lettres, chiffres, tirets et soulignés, 64 caractères au plus. Une
    /// référence hors de ce format est refusée avant d'aller plus loin.
    /// </summary>
    public static bool IsValid(string? reference) => reference is not null && Pattern().IsMatch(reference);

    /// <summary>
    /// Forme enregistrée et comparée en base : en majuscules. « r-2026-1 » et
    /// « R-2026-1 » désignent la même réservation.
    /// </summary>
    public static string Key(string reference) => reference.ToUpperInvariant();

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}
