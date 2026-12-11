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

    private readonly List<CallRing> _rings = [];

    private GuestCall()
    {
        // Pour Entity Framework.
    }

    public Guid Id { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public Guid LineId { get; private set; }
    public string ReservationReference { get; private set; } = string.Empty;

    /// <summary>Identifiant public du voyageur (le <c>sub</c> de son jeton).</summary>
    public Guid CallerId { get; private set; }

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
    /// Fait avancer la sonnerie quand le délai de l'étape est écoulé, ou
    /// quand tout le monde a refusé : on ajoute la ligne de secours (une
    /// seule fois), sinon l'appel est manqué.
    /// </summary>
    /// <param name="backupTargets">Employés de service sur la ligne de secours (vide s'il n'y en a pas).</param>
    /// <param name="backupTimeout">Délai de sonnerie de la ligne de secours.</param>
    public RingAdvance AdvanceRinging(IReadOnlyCollection<Guid> backupTargets, TimeSpan backupTimeout, DateTimeOffset now)
    {
        // Décroché ou annulé entre-temps : rien à faire. Le minuteur peut
        // arriver une fraction de seconde après un décroché, c'est normal.
        if (Status != CallStatus.Ringing)
        {
            return RingAdvance.None;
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

        Status = CallStatus.Missed;
        EndedAt = now;
        return RingAdvance.Missed;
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
        if (Status != CallStatus.Answered)
        {
            throw new RuleException(RuleCode.CallNotAnswered, "Personne n'a encore décroché : refusez l'appel pour faire taire votre poste.");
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
        if (Status != CallStatus.Answered || now - AnsweredAt < MaxDuration)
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
        if (Status != CallStatus.Missed || CallbackDoneAt is not null)
        {
            throw new RuleException(RuleCode.CallbackNotAvailable, "Il n'y a pas de rappel à faire pour cet appel.");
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
