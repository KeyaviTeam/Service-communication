namespace Atoo.Communication.Api.Calls.Domain;

public enum CallStatus
{
    /// <summary>Les postes sonnent, personne n'a encore décroché.</summary>
    Ringing,

    /// <summary>Un employé a décroché, la conversation est en cours.</summary>
    Answered,

    /// <summary>Conversation terminée.</summary>
    Ended,

    /// <summary>Le voyageur a raccroché avant que quelqu'un décroche.</summary>
    Cancelled,

    /// <summary>Personne n'a décroché : appel à rappeler.</summary>
    Missed,
}

public enum RingStage
{
    /// <summary>La ligne appelée sonne.</summary>
    Primary,

    /// <summary>La ligne de secours sonne en renfort (la ligne appelée sonne toujours).</summary>
    Backup,
}

public enum CallEndReason
{
    CallerHungUp,
    StaffHungUp,

    /// <summary>Durée maximale atteinte : protège contre un appel resté ouvert par erreur.</summary>
    MaxDurationReached,

    /// <summary>Le réceptionniste virtuel a terminé l'appel (son résumé est arrivé avant le raccroché du voyageur).</summary>
    AgentFinished,
}

/// <summary>Qui appelle qui.</summary>
public enum CallDirection
{
    /// <summary>Le voyageur appelle la réception (le cas d'origine).</summary>
    GuestToHotel,

    /// <summary>
    /// La réception rappelle le voyageur dans l'appli, depuis un appel à
    /// rappeler. Le téléphone du voyageur sonne (push d'appel).
    /// </summary>
    HotelToGuest,
}

/// <summary>Ce qu'a produit <see cref="GuestCall.AdvanceRinging"/>, pour prévenir les bons postes.</summary>
public enum RingAdvance
{
    /// <summary>Rien à faire : le délai n'est pas écoulé, ou l'appel ne sonne plus.</summary>
    None,

    /// <summary>La ligne de secours sonne désormais aussi.</summary>
    Escalated,

    /// <summary>Plus personne à faire sonner : l'appel est manqué.</summary>
    Missed,

    /// <summary>Plus personne à faire sonner : le réceptionniste virtuel prend l'appel.</summary>
    HandedToAgent,
}

/// <summary>
/// Un appel d'un voyageur vers une ligne de son hôtel, de la première
/// sonnerie au raccroché (ou au rappel, s'il a été manqué).
/// </summary>
/// <remarks>
/// Toutes les règles du cycle de vie sont ici, et seulement ici : la couche
/// HTTP et la base de données ne font que charger l'appel, appeler une
/// méthode et enregistrer. Une règle n'existe donc qu'en un seul endroit.
/// Le schéma des états est dans docs/contrat-appels.md, section 3.
/// </remarks>
public sealed class GuestCall
{
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Durée maximale d'un appel avec le réceptionniste virtuel : chaque minute
    /// est facturée par LiveKit, et un appel utile tient en quelques minutes.
    /// </summary>
    public static readonly TimeSpan AgentMaxDuration = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Durée de sonnerie d'un rappel de l'hôtel chez le voyageur : celle d'un
    /// appel téléphonique ordinaire avant la messagerie. Le push d'appel vit
    /// aussi longtemps, pas plus (un téléphone qui se réveille après ne sonne pas).
    /// </summary>
    public static readonly TimeSpan HotelToGuestRingTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Nom de l'hôtel gardé avec un rappel (pour la notification du voyageur).</summary>
    public const int HotelNameMaxLength = 200;

    /// <summary>Taille maximale du résumé gardé (JSON) : borne ce qu'un tiers peut faire écrire en base.</summary>
    public const int AgentSummaryMaxLength = 8000;

    private readonly List<CallRing> _rings = [];

    private GuestCall()
    {
        // Pour Entity Framework.
    }

    public Guid Id { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public Guid LineId { get; private set; }
    public string ReservationReference { get; private set; } = string.Empty;

    /// <summary>
    /// Identifiant public du voyageur (le <c>sub</c> de son jeton), quel que
    /// soit le sens de l'appel : c'est toujours « le voyageur de l'appel ».
    /// </summary>
    public Guid CallerId { get; private set; }

    /// <summary>Sens de l'appel. Les appels d'avant cette option sont tous <see cref="CallDirection.GuestToHotel"/>.</summary>
    public CallDirection Direction { get; private set; }

    /// <summary>Rappel de l'hôtel : l'employé qui a lancé l'appel (lui seul peut l'annuler).</summary>
    public Guid? PlacedBy { get; private set; }

    /// <summary>Rappel de l'hôtel : l'appel manqué qu'on rappelle.</summary>
    public Guid? CallbackOfCallId { get; private set; }

    /// <summary>Rappel de l'hôtel : nom de l'hôtel au moment de l'appel, pour la notification « Appel manqué ».</summary>
    public string? HotelName { get; private set; }

    /// <summary>Copiés au moment de l'appel, pour l'affichage sur le poste et l'historique.</summary>
    public string CallerName { get; private set; } = string.Empty;
    public string? RoomNumber { get; private set; }

    public CallStatus Status { get; private set; }
    public RingStage Stage { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>Fin de l'étape de sonnerie en cours : au-delà, bascule ou appel manqué.</summary>
    public DateTimeOffset RingDeadline { get; private set; }

    public DateTimeOffset? AnsweredAt { get; private set; }
    public Guid? AnsweredBy { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public CallEndReason? EndReason { get; private set; }

    /// <summary>
    /// Décroché par le réceptionniste virtuel et non par un employé. L'état
    /// reste <see cref="CallStatus.Answered"/> : les applis déjà installées
    /// connaissent cet état et affichent l'écran « en ligne » ; un état
    /// nouveau leur donnerait un écran vide.
    /// </summary>
    public bool AnsweredByAgent { get; private set; }

    /// <summary>Identifiant de la session de l'agent chez LiveKit : un résumé renvoyé deux fois n'est appliqué qu'une fois.</summary>
    public string? AgentJobId { get; private set; }

    /// <summary>Résumé de fin d'appel de l'agent (JSON normalisé : langue, demandes, messages, questions).</summary>
    public string? AgentSummaryJson { get; private set; }

    public DateTimeOffset? AgentSummaryAt { get; private set; }

    /// <summary>L'agent a pris un message pour la réception : l'appel apparaît dans « à rappeler ».</summary>
    public bool CallbackRequested { get; private set; }

    public Guid? CallbackClaimedBy { get; private set; }
    public DateTimeOffset? CallbackClaimedAt { get; private set; }
    public DateTimeOffset? CallbackDoneAt { get; private set; }

    /// <summary>
    /// Jeton de concurrence (colonne système <c>xmin</c> de PostgreSQL).
    /// Si deux employés décrochent au même instant, le second enregistrement
    /// échoue au lieu d'écraser le premier : un seul gagne.
    /// </summary>
    public uint Version { get; private set; }

    /// <summary>Postes qui ont sonné pour cet appel.</summary>
    public IReadOnlyList<CallRing> Rings => _rings;

    /// <summary>Appel encore vivant : il compte pour « un seul appel à la fois par séjour ».</summary>
    public bool IsOngoing => Status is CallStatus.Ringing or CallStatus.Answered;

    /// <summary>Tous ceux qu'on a fait sonner ont refusé : inutile d'attendre le délai.</summary>
    public bool EveryoneDeclined => _rings.Count > 0 && _rings.All(r => r.DeclinedAt is not null);

    /// <summary>
    /// Lance un appel : la ligne d'entrée de l'hôtel sonne sur les postes de
    /// service indiqués.
    /// </summary>
    /// <param name="ringTargets">Employés de service sur la ligne, à faire sonner.</param>
    public static GuestCall Start(StayContext stay, CallLine line, Guid callerId, IReadOnlyCollection<Guid> ringTargets, DateTimeOffset now) =>
        Start(stay, line, callerId, ringTargets, backupTargets: [], CallLine.DefaultRingTimeout, now);

    /// <summary>
    /// Lance un appel. Si personne n'est de service sur la ligne appelée mais
    /// que la ligne de secours a quelqu'un, on passe directement au secours
    /// plutôt que de refuser l'appel.
    /// </summary>
    /// <param name="lineTargets">Employés de service sur la ligne d'entrée.</param>
    /// <param name="backupTargets">Employés de service sur la ligne de secours (vide s'il n'y en a pas).</param>
    /// <param name="backupTimeout">Délai de sonnerie de la ligne de secours.</param>
    public static GuestCall Start(
        StayContext stay,
        CallLine line,
        Guid callerId,
        IReadOnlyCollection<Guid> lineTargets,
        IReadOnlyCollection<Guid> backupTargets,
        TimeSpan backupTimeout,
        DateTimeOffset now)
    {
        // Erreurs de programmation, pas de règle métier : la couche service
        // doit toujours passer la ligne d'entrée de l'hôtel du séjour.
        ArgumentOutOfRangeException.ThrowIfNotEqual(line.EstablishmentId, stay.EstablishmentId, nameof(line));
        if (!line.IsGuestEntry)
        {
            throw new ArgumentException("Un voyageur n'appelle que la ligne d'entrée de l'hôtel.", nameof(line));
        }

        // Personne sur la ligne appelée : le secours sonne d'emblée, et il
        // n'y aura pas d'autre bascule ensuite (étape « secours » directement).
        var startOnBackup = lineTargets.Count == 0;
        var ringTargets = startOnBackup ? backupTargets : lineTargets;
        if (ringTargets.Count == 0)
        {
            throw new RuleException(RuleCode.NoOneOnDuty, "Personne n'est disponible pour répondre en ce moment.");
        }
        var stage = startOnBackup ? RingStage.Backup : RingStage.Primary;

        var call = new GuestCall
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = stay.EstablishmentId,
            LineId = line.Id,
            ReservationReference = stay.Reference,
            CallerId = callerId,
            CallerName = stay.GuestName,
            RoomNumber = stay.RoomNumber,
            Status = CallStatus.Ringing,
            Stage = stage,
            CreatedAt = now,
            RingDeadline = now + (startOnBackup ? backupTimeout : line.RingTimeout),
        };
        call.AddRings(ringTargets, stage, now);
        return call;
    }

    /// <summary>
    /// Appel arrivé alors que personne n'était de service (ni sur la ligne,
    /// ni en secours) : rien ne sonne, mais l'appel est gardé comme manqué
    /// pour que la réception le voie dans « à rappeler » en ouvrant Business.
    /// </summary>
    /// <remarks>
    /// Mêmes vérifications que <c>Start</c> : seule la ligne d'entrée de
    /// l'hôtel du séjour est acceptée.
    /// </remarks>
    public static GuestCall MissedWithNoOneOnDuty(StayContext stay, CallLine line, Guid callerId, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(line.EstablishmentId, stay.EstablishmentId, nameof(line));
        if (!line.IsGuestEntry)
        {
            throw new ArgumentException("Un voyageur n'appelle que la ligne d'entrée de l'hôtel.", nameof(line));
        }

        return new GuestCall
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = stay.EstablishmentId,
            LineId = line.Id,
            ReservationReference = stay.Reference,
            CallerId = callerId,
            CallerName = stay.GuestName,
            RoomNumber = stay.RoomNumber,
            // Manqué d'emblée : pas de sonnerie, donc rien d'« en cours »
            // qui bloquerait un nouvel appel du voyageur.
            Status = CallStatus.Missed,
            Stage = RingStage.Primary,
            CreatedAt = now,
            RingDeadline = now,
            EndedAt = now,
        };
    }

    /// <summary>
    /// Appel pris tout de suite par le réceptionniste virtuel : personne ne
    /// sonne (mode « à la place de l'équipe », ou personne de service).
    /// </summary>
    /// <remarks>Mêmes vérifications que <c>Start</c>.</remarks>
    public static GuestCall StartWithAgent(StayContext stay, CallLine line, Guid callerId, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(line.EstablishmentId, stay.EstablishmentId, nameof(line));
        if (!line.IsGuestEntry)
        {
            throw new ArgumentException("Un voyageur n'appelle que la ligne d'entrée de l'hôtel.", nameof(line));
        }

        return new GuestCall
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = stay.EstablishmentId,
            LineId = line.Id,
            ReservationReference = stay.Reference,
            CallerId = callerId,
            CallerName = stay.GuestName,
            RoomNumber = stay.RoomNumber,
            Status = CallStatus.Answered,
            Stage = RingStage.Primary,
            CreatedAt = now,
            RingDeadline = now,
            AnsweredAt = now,
            AnsweredByAgent = true,
        };
    }

    /// <summary>
    /// La réception rappelle le voyageur dans l'appli, depuis un appel à
    /// rappeler. L'employé prend le rappel en charge au passage (refusé si un
    /// collègue l'a déjà) ; le téléphone du voyageur sonne
    /// <see cref="HotelToGuestRingTimeout"/>.
    /// </summary>
    /// <remarks>
    /// La couche service a déjà vérifié : l'employé est membre de la ligne
    /// appelée, le séjour est dans sa période de contact, aucun appel n'est en
    /// cours pour ce séjour et la limite de rappels n'est pas atteinte
    /// (<see cref="CallLimits.EnsureCanCallBack"/>).
    /// </remarks>
    /// <param name="missed">L'appel à rappeler, suivi par le contexte : sa prise en charge est enregistrée avec le rappel.</param>
    /// <param name="stay">Le séjour de cet appel, relu au moment de rappeler (nom et chambre à jour).</param>
    /// <param name="hotelName">Nom de l'hôtel s'il est connu, pour la notification du voyageur.</param>
    public static GuestCall CallBack(GuestCall missed, StayContext stay, Guid employeeId, string? hotelName, DateTimeOffset now)
    {
        // Erreurs de programmation : le service passe toujours le séjour de l'appel.
        ArgumentOutOfRangeException.ThrowIfNotEqual(stay.EstablishmentId, missed.EstablishmentId, nameof(stay));
        if (!string.Equals(stay.Reference, missed.ReservationReference, StringComparison.Ordinal))
        {
            throw new ArgumentException("Le séjour ne correspond pas à l'appel rappelé.", nameof(stay));
        }

        // Vérifie que le rappel est à faire et le réserve à cet employé.
        missed.ClaimCallback(employeeId, now);

        var name = TrimHotelName(hotelName);

        return new GuestCall
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = missed.EstablishmentId,
            LineId = missed.LineId,
            ReservationReference = missed.ReservationReference,
            CallerId = missed.CallerId,
            CallerName = stay.GuestName,
            RoomNumber = stay.RoomNumber,
            Direction = CallDirection.HotelToGuest,
            PlacedBy = employeeId,
            CallbackOfCallId = missed.Id,
            HotelName = name,
            Status = CallStatus.Ringing,
            Stage = RingStage.Primary,
            CreatedAt = now,
            RingDeadline = now + HotelToGuestRingTimeout,
        };
    }

    /// <summary>
    /// La réception appelle le voyageur dans l'appli depuis sa réservation
    /// (bouton « Appeler » de la fiche), sans appel manqué à rappeler. Même
    /// sonnerie que le rappel : <see cref="HotelToGuestRingTimeout"/>.
    /// </summary>
    /// <remarks>
    /// La couche service a déjà vérifié : la réservation est de cet hôtel, le
    /// voyageur a un compte Atoo, le séjour est en cours ou à venir
    /// (<see cref="ContactWindow.IsOpenForHotel"/>), aucun appel n'est en cours
    /// et la limite d'appels n'est pas atteinte.
    /// </remarks>
    /// <param name="stay">Le séjour, lu pour cet hôtel au moment d'appeler.</param>
    /// <param name="lineId">La ligne d'entrée des voyageurs : l'appel y est rangé comme un rappel.</param>
    /// <param name="guestId">Le compte du voyageur, celui que la notification fait sonner.</param>
    /// <param name="hotelName">Nom de l'hôtel s'il est connu, pour la notification du voyageur.</param>
    public static GuestCall CallGuest(StayContext stay, Guid lineId, Guid guestId, Guid employeeId, string? hotelName, DateTimeOffset now)
    {
        // Erreurs de programmation : le service passe toujours un voyageur et une ligne réels.
        ArgumentOutOfRangeException.ThrowIfEqual(guestId, Guid.Empty, nameof(guestId));
        ArgumentOutOfRangeException.ThrowIfEqual(lineId, Guid.Empty, nameof(lineId));

        return new GuestCall
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = stay.EstablishmentId,
            LineId = lineId,
            ReservationReference = stay.Reference,
            CallerId = guestId,
            CallerName = stay.GuestName,
            RoomNumber = stay.RoomNumber,
            Direction = CallDirection.HotelToGuest,
            PlacedBy = employeeId,
            CallbackOfCallId = null,
            HotelName = TrimHotelName(hotelName),
            Status = CallStatus.Ringing,
            Stage = RingStage.Primary,
            CreatedAt = now,
            RingDeadline = now + HotelToGuestRingTimeout,
        };
    }

    /// <summary>Nom affiché dans la notification : vide = aucun, coupé à <see cref="HotelNameMaxLength"/>.</summary>
    private static string? TrimHotelName(string? hotelName)
    {
        var name = string.IsNullOrWhiteSpace(hotelName) ? null : hotelName.Trim();
        return name is { Length: > HotelNameMaxLength } ? name[..HotelNameMaxLength] : name;
    }

    /// <summary>Le voyageur décroche le rappel de l'hôtel. Renvoyer la demande n'est pas une erreur.</summary>
    public void AnswerByGuest(Guid guestId, DateTimeOffset now)
    {
        EnsureGuestOfHotelCall(guestId);
        if (Status == CallStatus.Answered)
        {
            return;
        }
        if (Status != CallStatus.Ringing)
        {
            throw new RuleException(RuleCode.CallNotRinging, "Cet appel ne sonne plus.");
        }

        Status = CallStatus.Answered;
        AnsweredAt = now;
        // L'employé qui appelle est déjà dans la conversation : c'est lui qui
        // « a décroché » au sens du raccroché et de la durée maximale.
        AnsweredBy = PlacedBy;
    }

    /// <summary>
    /// Le voyageur refuse le rappel de l'hôtel : l'appel se termine sans
    /// réponse. Sans effet s'il ne sonne plus (refus envoyé deux fois).
    /// </summary>
    /// <returns>Vrai si l'appel vient de se terminer.</returns>
    public bool DeclineByGuest(Guid guestId, DateTimeOffset now)
    {
        EnsureGuestOfHotelCall(guestId);
        if (Status != CallStatus.Ringing)
        {
            return false;
        }
        Status = CallStatus.Missed;
        EndedAt = now;
        return true;
    }

    /// <summary>
    /// Fait avancer la sonnerie quand le délai de l'étape est écoulé, ou
    /// quand tout le monde a refusé : on ajoute la ligne de secours (une
    /// seule fois), sinon l'appel est manqué.
    /// </summary>
    /// <param name="backupTargets">Employés de service sur la ligne de secours (vide s'il n'y en a pas).</param>
    /// <param name="backupTimeout">Délai de sonnerie de la ligne de secours.</param>
    /// <param name="agentTakesOver">Le réceptionniste virtuel de l'hôtel prend les appels sans réponse.</param>
    public RingAdvance AdvanceRinging(IReadOnlyCollection<Guid> backupTargets, TimeSpan backupTimeout, DateTimeOffset now, bool agentTakesOver = false)
    {
        // Décroché ou annulé entre-temps : rien à faire. Le minuteur peut
        // arriver une fraction de seconde après un décroché, c'est normal.
        if (Status != CallStatus.Ringing)
        {
            return RingAdvance.None;
        }

        // Rappel de l'hôtel : un seul téléphone sonne, celui du voyageur. Pas
        // de secours ni d'agent : sans réponse au bout du délai, c'est manqué.
        if (Direction == CallDirection.HotelToGuest)
        {
            if (now < RingDeadline)
            {
                return RingAdvance.None;
            }
            Status = CallStatus.Missed;
            EndedAt = now;
            return RingAdvance.Missed;
        }

        if (now < RingDeadline && !EveryoneDeclined)
        {
            return RingAdvance.None;
        }

        // Ceux qui ont déjà sonné ne sonnent pas une seconde fois.
        var newTargets = backupTargets.Where(id => _rings.All(r => r.EmployeeId != id)).ToList();
        if (Stage == RingStage.Primary && newTargets.Count > 0)
        {
            Stage = RingStage.Backup;
            RingDeadline = now + backupTimeout;
            AddRings(newTargets, RingStage.Backup, now);
            return RingAdvance.Escalated;
        }

        if (agentTakesOver)
        {
            // Les postes cessent de sonner : l'agent décroche à leur place.
            Status = CallStatus.Answered;
            AnsweredAt = now;
            AnsweredByAgent = true;
            return RingAdvance.HandedToAgent;
        }

        Status = CallStatus.Missed;
        EndedAt = now;
        return RingAdvance.Missed;
    }

    /// <summary>
    /// L'agent n'a pas pu rejoindre l'appel (LiveKit injoignable, agent non
    /// déployé) : l'appel redevient un appel manqué, à rappeler, comme avant
    /// l'option. Sans effet si l'agent n'avait pas l'appel.
    /// </summary>
    /// <returns>Vrai si l'appel vient de passer en manqué.</returns>
    public bool AgentUnavailable(DateTimeOffset now)
    {
        if (!AnsweredByAgent || Status != CallStatus.Answered)
        {
            return false;
        }
        AnsweredByAgent = false;
        AnsweredAt = null;
        Status = CallStatus.Missed;
        EndedAt = now;
        return true;
    }

    /// <summary>
    /// Résumé de fin d'appel envoyé par l'agent. Termine l'appel s'il était
    /// encore en cours ; un message pour la réception le met dans « à rappeler ».
    /// </summary>
    /// <param name="jobId">Session de l'agent : le même résumé reçu deux fois n'est appliqué qu'une fois.</param>
    /// <param name="summaryJson">Résumé déjà vérifié et normalisé par la couche service.</param>
    /// <returns>Vrai si le résumé vient d'être appliqué (faux s'il l'était déjà).</returns>
    public bool RecordAgentSummary(string jobId, string summaryJson, bool callbackRequested, DateTimeOffset now)
    {
        if (!AnsweredByAgent)
        {
            throw new RuleException(RuleCode.CallNotFound, "Appel introuvable.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(summaryJson.Length, AgentSummaryMaxLength, nameof(summaryJson));

        if (AgentSummaryAt is not null)
        {
            // Renvoi du même résumé : rien à faire. Un autre résumé pour le
            // même appel est refusé, il ne remplace pas le premier.
            return AgentJobId == jobId
                ? false
                : throw new RuleException(RuleCode.CallNotFound, "Appel introuvable.");
        }

        if (Status == CallStatus.Answered)
        {
            Finish(CallEndReason.AgentFinished, now);
        }
        AgentJobId = jobId;
        AgentSummaryJson = summaryJson;
        AgentSummaryAt = now;
        CallbackRequested = callbackRequested;
        return true;
    }

    /// <summary>Un employé décroche. Le premier gagne.</summary>
    public void Answer(Guid employeeId, DateTimeOffset now)
    {
        if (Status == CallStatus.Answered)
        {
            // Même personne qui renvoie sa demande (réseau instable) : on ne
            // la refuse pas, c'est déjà fait.
            if (AnsweredBy == employeeId)
            {
                return;
            }
            throw new RuleException(RuleCode.CallAlreadyAnswered, "Un collègue a déjà décroché.");
        }
        if (Status != CallStatus.Ringing)
        {
            throw new RuleException(RuleCode.CallNotRinging, "Cet appel ne sonne plus.");
        }

        _ = ActiveRingFor(employeeId)
            ?? throw new RuleException(RuleCode.NotARingTarget, "Votre poste n'a pas été appelé pour cet appel.");

        Status = CallStatus.Answered;
        AnsweredAt = now;
        AnsweredBy = employeeId;
    }

    /// <summary>Un employé fait taire son poste. Les autres continuent de sonner.</summary>
    public void Decline(Guid employeeId, DateTimeOffset now)
    {
        if (Status != CallStatus.Ringing)
        {
            throw new RuleException(RuleCode.CallNotRinging, "Cet appel ne sonne plus.");
        }

        var ring = _rings.FirstOrDefault(r => r.EmployeeId == employeeId)
            ?? throw new RuleException(RuleCode.NotARingTarget, "Votre poste n'a pas été appelé pour cet appel.");
        ring.Decline(now);
    }

    /// <summary>
    /// Le voyageur raccroche : annulation s'il n'y avait pas encore de
    /// réponse, fin de conversation sinon. Sans effet sur un appel déjà clos.
    /// </summary>
    public void HangUpByCaller(Guid callerId, DateTimeOffset now)
    {
        if (callerId != CallerId)
        {
            throw new RuleException(RuleCode.NotCallParticipant, "Ce n'est pas votre appel.");
        }

        switch (Status)
        {
            case CallStatus.Ringing when Direction == CallDirection.HotelToGuest:
                // Raccrocher un rappel qui sonne, c'est le refuser.
                DeclineByGuest(callerId, now);
                break;
            case CallStatus.Ringing:
                Status = CallStatus.Cancelled;
                EndedAt = now;
                break;
            case CallStatus.Answered:
                Finish(CallEndReason.CallerHungUp, now);
                break;
            default:
                // Déjà terminé : raccrocher deux fois n'est pas une erreur.
                break;
        }
    }

    /// <summary>L'employé qui a décroché raccroche.</summary>
    public void HangUpByStaff(Guid employeeId, DateTimeOffset now)
    {
        if (Status is CallStatus.Ended or CallStatus.Cancelled or CallStatus.Missed)
        {
            return;
        }
        if (Status == CallStatus.Ringing && Direction == CallDirection.HotelToGuest)
        {
            // L'employé renonce avant que le voyageur décroche.
            if (PlacedBy != employeeId)
            {
                throw new RuleException(RuleCode.NotCallParticipant, "Un collègue a lancé cet appel.");
            }
            Status = CallStatus.Cancelled;
            EndedAt = now;
            return;
        }
        if (Status != CallStatus.Answered)
        {
            throw new RuleException(RuleCode.CallNotAnswered, "Personne n'a encore décroché : refusez l'appel pour faire taire votre poste.");
        }
        if (AnsweredByAgent)
        {
            throw new RuleException(RuleCode.NotCallParticipant, "Le réceptionniste virtuel est en ligne sur cet appel.");
        }
        if (AnsweredBy != employeeId)
        {
            throw new RuleException(RuleCode.NotCallParticipant, "Un collègue est en ligne sur cet appel.");
        }
        Finish(CallEndReason.StaffHungUp, now);
    }

    /// <summary>Coupe une conversation qui dure anormalement longtemps.</summary>
    /// <returns>Vrai si l'appel vient d'être coupé.</returns>
    public bool EndIfTooLong(DateTimeOffset now)
    {
        var limit = AnsweredByAgent ? AgentMaxDuration : MaxDuration;
        if (Status != CallStatus.Answered || now - AnsweredAt < limit)
        {
            return false;
        }
        Finish(CallEndReason.MaxDurationReached, now);
        return true;
    }

    /// <summary>Un membre de la ligne prend en charge le rappel d'un appel manqué.</summary>
    public void ClaimCallback(Guid employeeId, DateTimeOffset now)
    {
        EnsureCallbackOpen();
        if (CallbackClaimedBy == employeeId)
        {
            return;
        }
        if (CallbackClaimedBy is not null)
        {
            throw new RuleException(RuleCode.CallbackAlreadyClaimed, "Un collègue s'occupe déjà de ce rappel.");
        }
        CallbackClaimedBy = employeeId;
        CallbackClaimedAt = now;
    }

    /// <summary>Le rappel est fait. Le prendre en charge au passage s'il ne l'était pas.</summary>
    public void CompleteCallback(Guid employeeId, DateTimeOffset now)
    {
        ClaimCallback(employeeId, now);
        CallbackDoneAt = now;
    }

    private void EnsureCallbackOpen()
    {
        // À rappeler : un appel manqué, ou un appel du réceptionniste virtuel
        // où le voyageur a laissé un message pour la réception.
        // Un rappel de l'hôtel resté sans réponse n'est pas, lui, « à rappeler » :
        // l'appel d'origine reste ouvert, c'est lui qu'on rappelle.
        var needsCallback = Direction == CallDirection.GuestToHotel
            && (Status == CallStatus.Missed || (AnsweredByAgent && CallbackRequested));
        if (!needsCallback || CallbackDoneAt is not null)
        {
            throw new RuleException(RuleCode.CallbackNotAvailable, "Il n'y a pas de rappel à faire pour cet appel.");
        }
    }

    /// <summary>Les gestes du voyageur sur un rappel : seulement le sien, seulement un rappel de l'hôtel.</summary>
    private void EnsureGuestOfHotelCall(Guid guestId)
    {
        // Même réponse dans les deux cas : on n'apprend rien sur un appel qui n'est pas le sien.
        if (Direction != CallDirection.HotelToGuest || guestId != CallerId)
        {
            throw new RuleException(RuleCode.CallNotFound, "Appel introuvable.");
        }
    }

    private void Finish(CallEndReason reason, DateTimeOffset now)
    {
        Status = CallStatus.Ended;
        EndReason = reason;
        EndedAt = now;
    }

    private void AddRings(IEnumerable<Guid> employeeIds, RingStage stage, DateTimeOffset now)
    {
        foreach (var employeeId in employeeIds.Distinct())
        {
            _rings.Add(new CallRing(Id, employeeId, stage, now));
        }
    }

    private CallRing? ActiveRingFor(Guid employeeId) =>
        _rings.FirstOrDefault(r => r.EmployeeId == employeeId && r.DeclinedAt is null);
}

/// <summary>Un poste qui a sonné pour un appel.</summary>
public sealed class CallRing
{
    private CallRing()
    {
        // Pour Entity Framework.
    }

    public CallRing(Guid callId, Guid employeeId, RingStage stage, DateTimeOffset rungAt)
    {
        CallId = callId;
        EmployeeId = employeeId;
        Stage = stage;
        RungAt = rungAt;
    }

    public Guid CallId { get; private set; }
    public Guid EmployeeId { get; private set; }
    public RingStage Stage { get; private set; }
    public DateTimeOffset RungAt { get; private set; }
    public DateTimeOffset? DeclinedAt { get; private set; }

    public void Decline(DateTimeOffset now) => DeclinedAt ??= now;
}

/// <summary>Garde-fous contre les appels abusifs, avant même de faire sonner.</summary>
public static class CallLimits
{
    public const int MaxAttemptsPerWindow = 5;
    public static readonly TimeSpan AttemptsWindow = TimeSpan.FromMinutes(10);

    /// <summary>Rappels de l'hôtel vers un même séjour, sur la même fenêtre : on ne harcèle pas un voyageur.</summary>
    public const int MaxCallbacksPerWindow = 3;

    /// <param name="recentCallbacks">Rappels de l'hôtel vers ce séjour sur les 10 dernières minutes.</param>
    /// <param name="hasOngoingCallForStay">Un appel sonne ou est en cours pour ce séjour (dans un sens ou dans l'autre).</param>
    public static void EnsureCanCallBack(int recentCallbacks, bool hasOngoingCallForStay)
    {
        if (hasOngoingCallForStay)
        {
            throw new RuleException(RuleCode.CallInProgress, "Un appel est déjà en cours avec ce client.");
        }
        if (recentCallbacks >= MaxCallbacksPerWindow)
        {
            throw new RuleException(RuleCode.TooManyCalls, "Plusieurs appels sans réponse : réessayez dans quelques minutes, ou écrivez-lui.");
        }
    }

    /// <param name="recentAttempts">Appels lancés par ce voyageur sur les 10 dernières minutes.</param>
    /// <param name="hasOngoingCallForStay">Un appel sonne ou est en cours pour ce séjour.</param>
    public static void EnsureCanStart(int recentAttempts, bool hasOngoingCallForStay)
    {
        if (hasOngoingCallForStay)
        {
            throw new RuleException(RuleCode.CallInProgress, "Un appel est déjà en cours pour ce séjour.");
        }
        if (recentAttempts >= MaxAttemptsPerWindow)
        {
            throw new RuleException(RuleCode.TooManyCalls, "Trop d'appels en peu de temps : réessayez dans quelques minutes.");
        }
    }
}
