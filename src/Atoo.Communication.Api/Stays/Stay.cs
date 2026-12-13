using Atoo.Communication.Api.Calls.Application;

namespace Atoo.Communication.Api.Stays;

/// <summary>
/// Copie locale d'une réservation, tenue à jour par les messages du service
/// Hébergement (file <c>communication.reservation-events</c>). Le service ne
/// demande plus rien à personne pour savoir si un voyageur peut appeler ou
/// écrire à son hôtel : il le lit ici.
/// </summary>
/// <remarks>
/// <para>
/// <b>Seulement les réservations confirmées.</b> Le voyageur ne voit un
/// séjour (appels, conversation) qu'une fois la réservation confirmée, ou si
/// l'arrivée ou le départ sont connus (ils impliquent la confirmation). Une
/// réservation refusée ou expirée sans avoir été confirmée reste invisible.
/// </para>
/// <para>
/// <b>Ordre des messages.</b> RabbitMQ peut livrer les messages dans le
/// désordre (renvoi après une panne). Le séjour est créé par le premier
/// message reçu, quel qu'il soit. Le départ et la fermeture (annulation,
/// refus, expiration) sont définitifs : un message plus ancien arrivé en
/// retard ne les défait jamais. Une confirmation plus ancienne que celle déjà
/// appliquée est ignorée. L'heure de départ (<see cref="DepartureAt"/>) ne
/// fait qu'avancer : un « départ passé » plus ancien qu'une prolongation déjà
/// appliquée est ignoré.
/// </para>
/// <para>
/// <b>Fin du contact.</b> Une fois l'heure de départ passée, ou le départ
/// enregistré, le voyageur ne peut plus appeler l'hôtel ni lui écrire par
/// l'appli (ses messages restent lisibles). Une prolongation (départ tardif
/// ou nuits de plus) rouvre l'un et l'autre jusqu'à la nouvelle heure, sauf
/// si le départ est déjà enregistré.
/// </para>
/// <para>
/// <b>Données personnelles.</b> Seul le nom du contact est gardé, pour
/// l'afficher à la réception. Ni e-mail, ni téléphone, ni montants.
/// </para>
/// </remarks>
public sealed class Stay
{
    public const int GuestNameMaxLength = 120;

    /// <summary>20 chambres de 20 caractères au plus, séparées par « , ».</summary>
    public const int RoomsMaxLength = 500;

    private Stay()
    {
    }

    /// <summary>Identifiant public de la réservation (clé, stable).</summary>
    public Guid ReservationId { get; private set; }

    /// <summary>Référence lisible, en majuscules (<see cref="StayReference.Key"/>) : c'est elle que l'appli envoie.</summary>
    public string Reference { get; private set; } = string.Empty;

    public Guid EstablishmentId { get; private set; }

    /// <summary>Compte Keycloak du voyageur ; <c>null</c> sans compte (réservation au comptoir) : il ne peut alors rien faire par l'appli.</summary>
    public Guid? GuestId { get; private set; }

    /// <summary>Nom du contact, affiché sur le poste qui sonne.</summary>
    public string? GuestName { get; private set; }

    /// <summary>Numéros des chambres attribuées (« 101, 102 »), connus à l'arrivée.</summary>
    public string? Rooms { get; private set; }

    /// <summary>Dates de la réservation, heure locale de l'hôtel. Connues dès le premier message.</summary>
    public DateOnly CheckIn { get; private set; }

    public DateOnly CheckOut { get; private set; }

    public DateTimeOffset? ConfirmedAt { get; private set; }
    public DateTimeOffset? CheckedInAt { get; private set; }
    public DateTimeOffset? CheckedOutAt { get; private set; }

    /// <summary>
    /// Heure de départ connue (<c>stay.departure_passed</c> ou
    /// <c>stay.extended</c>) : jour de départ à l'heure de départ de l'hôtel,
    /// ou au départ tardif accordé. <c>null</c> tant qu'aucun des deux
    /// messages n'est arrivé : seule la date de départ compte alors.
    /// </summary>
    public DateTimeOffset? DepartureAt { get; private set; }

    /// <summary>Annulée, refusée ou expirée : définitif.</summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Instant (<c>occurredAt</c>) de la dernière confirmation appliquée.</summary>
    public DateTimeOffset? ConfirmedEventAt { get; private set; }

    /// <summary>
    /// Version de ligne (xmin) : deux messages du même séjour traités au même
    /// instant ne s'écrasent pas ; le second échoue, est remis en file et
    /// rejoué sur l'état à jour.
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>Confirmée (directement, ou parce que le voyageur est arrivé ou reparti).</summary>
    public bool IsConfirmed => ConfirmedAt is not null || CheckedInAt is not null || CheckedOutAt is not null;

    /// <summary>Fermée sans que le séjour ait eu lieu : la conversation reste lisible, plus d'envoi.</summary>
    public bool IsCancelled => ClosedAt is not null && CheckedInAt is null;

    /// <summary>On peut appeler l'hôtel : confirmée, ni fermée, ni repartie (la plage de dates est jugée à part).</summary>
    public bool IsActive => IsConfirmed && ClosedAt is null && CheckedOutAt is null;

    /// <summary>
    /// Fin du contact du voyageur avec l'hôtel par l'appli (appels, nouveaux
    /// messages) : le plus tôt du départ enregistré et de l'heure de départ
    /// connue. <c>null</c> : ni l'un ni l'autre n'est connu.
    /// </summary>
    public DateTimeOffset? GuestContactEndsAt => (CheckedOutAt, DepartureAt) switch
    {
        ({ } left, { } departure) => left < departure ? left : departure,
        ({ } left, null) => left,
        (null, var departure) => departure,
    };

    /// <summary>Séjour encore inconnu : créé par le premier message reçu, avec ses dates.</summary>
    public static Stay Open(Guid reservationId, string reference, Guid establishmentId, Guid? guestId, DateOnly checkIn, DateOnly checkOut) => new()
    {
        ReservationId = reservationId,
        Reference = StayReference.Key(reference),
        EstablishmentId = establishmentId,
        GuestId = guestId,
        CheckIn = checkIn,
        CheckOut = checkOut,
    };

    /// <summary>
    /// Le message parle-t-il bien de CE séjour ? Une réservation ne change ni
    /// de référence ni d'hôtel : sinon le message est faux (file d'erreur).
    /// </summary>
    public bool Matches(string reference, Guid establishmentId) =>
        Reference == StayReference.Key(reference) && EstablishmentId == establishmentId;

    /// <summary>Confirmation (ou nouvelle confirmation, dates changées). Ignorée si une plus récente est déjà appliquée.</summary>
    public void Confirm(Guid? guestId, string? guestName, DateOnly checkIn, DateOnly checkOut, DateTimeOffset confirmedAt, DateTimeOffset occurredAt)
    {
        if (ConfirmedEventAt is { } applied && occurredAt < applied)
        {
            return;
        }
        GuestId = guestId;
        GuestName = guestName;
        CheckIn = checkIn;
        CheckOut = checkOut;
        ConfirmedAt = confirmedAt;
        ConfirmedEventAt = occurredAt;
    }

    /// <summary>Arrivée : les chambres, et la date de départ prévue (elle peut avoir changé au comptoir).</summary>
    public void CheckInAt(Guid? guestId, string rooms, DateTimeOffset checkedInAt, DateOnly checkOut)
    {
        // Le compte n'est repris que s'il n'est pas déjà connu.
        GuestId ??= guestId;
        Rooms = rooms;
        CheckedInAt = checkedInAt;
        if (CheckedOutAt is null)
        {
            CheckOut = checkOut;
        }
    }

    /// <summary>Départ : définitif. Un second départ ne change rien.</summary>
    public void CheckOutAt(Guid? guestId, DateTimeOffset checkedOutAt)
    {
        if (CheckedOutAt is not null)
        {
            return;
        }
        GuestId ??= guestId;
        CheckedOutAt = checkedOutAt;
    }

    /// <summary>
    /// L'heure de départ est passée sans départ enregistré. Ignoré si une
    /// prolongation a déjà repoussé l'heure de départ plus loin (message livré
    /// en retard) : le séjour reste ouvert jusqu'à la nouvelle heure.
    /// </summary>
    public void DeparturePassed(Guid? guestId, DateTimeOffset departureAt)
    {
        if (DepartureAt is { } known && departureAt < known)
        {
            return;
        }
        GuestId ??= guestId;
        DepartureAt = departureAt;
    }

    /// <summary>
    /// Prolongation : nouvelle date et nouvelle heure de départ. Sans effet si
    /// le voyageur est déjà reparti (le départ est définitif) ou si une heure
    /// de départ égale ou plus tardive est déjà connue (prolongation plus
    /// ancienne livrée en retard, ou départ déjà passé à cette même heure).
    /// </summary>
    public void Extend(Guid? guestId, DateOnly checkOut, DateTimeOffset departureAt)
    {
        if (CheckedOutAt is not null || (DepartureAt is { } known && departureAt <= known))
        {
            return;
        }
        GuestId ??= guestId;
        CheckOut = checkOut;
        DepartureAt = departureAt;
    }

    /// <summary>Annulation, refus ou expiration : définitif. Une seconde fermeture ne change rien.</summary>
    public void Close(DateTimeOffset closedAt)
    {
        ClosedAt ??= closedAt;
    }
}
