using Atoo.Communication.Api.Calls.Agent;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Media;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Operations;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>Ce que fait un voyageur : vérifier qu'il peut appeler, appeler, raccrocher.</summary>
public sealed class GuestCallService(
    CommunicationDbContext db,
    IStayDirectory stays,
    RingTargets targets,
    ICallNotifier notifier,
    LiveKitTokenIssuer media,
    AgentHandOff agent,
    TimeProvider clock,
    CommunicationMetrics metrics)
{
    /// <summary>Réponse à « puis-je appeler ? ». Sans motif quand c'est possible.</summary>
    public sealed record Availability(bool Available, RuleCode? Reason);

    /// <summary>Raisons qui empêchent d'appeler sans être une erreur : l'application propose alors un message.</summary>
    private static readonly RuleCode[] UnavailabilityReasons =
    [
        RuleCode.NoOneOnDuty,
        RuleCode.OutsideContactWindow,
        RuleCode.NoGuestLine,
        RuleCode.CallInProgress,
        RuleCode.TooManyCalls,
    ];

    public async Task<Availability> CheckAsync(Guid guestId, string reference, CancellationToken cancellationToken)
    {
        try
        {
            var plan = await PlanAsync(guestId, reference, cancellationToken);
            if (await agent.ActiveForAsync(plan.Stay.EstablishmentId, cancellationToken) is not null)
            {
                // Réceptionniste virtuel activé : quelqu'un répond toujours,
                // même sans personne de service.
                return new Availability(true, null);
            }
            // On fait décider le domaine, sans rien enregistrer : la règle
            // « personne de service » reste écrite à un seul endroit.
            _ = plan.Start(guestId);
            return new Availability(true, null);
        }
        catch (RuleException rule) when (UnavailabilityReasons.Contains(rule.Code))
        {
            return new Availability(false, rule.Code);
        }
    }

    public async Task<(GuestCall Call, MediaAccess Media)> StartAsync(Guid guestId, string reference, CancellationToken cancellationToken)
    {
        var plan = await PlanAsync(guestId, reference, cancellationToken);
        var receptionist = await agent.ActiveForAsync(plan.Stay.EstablishmentId, cancellationToken);
        RuleException? noOneOnDuty = null;
        GuestCall? call = null;

        // 1. L'équipe d'abord, sauf si le réceptionniste la remplace à cette heure-ci.
        if (receptionist is null || !receptionist.ReplacesTeamAt(plan.Now, plan.Stay.HotelTimeZone))
        {
            (call, noOneOnDuty) = TryRingTeam(plan, guestId);
        }

        // 2. Le réceptionniste virtuel : à la place de l'équipe, ou personne de service.
        if (call is null && receptionist is not null)
        {
            var agentCall = GuestCall.StartWithAgent(plan.Stay, plan.Line, guestId, plan.Now);
            if (await agent.TrySendAsync(agentCall, plan.Stay, receptionist.Notes, cancellationToken))
            {
                call = agentCall;
            }
            else if (noOneOnDuty is null)
            {
                // Agent injoignable alors qu'il remplaçait l'équipe : on fait
                // sonner l'équipe, comme sans l'option.
                (call, noOneOnDuty) = TryRingTeam(plan, guestId);
            }
        }

        if (call is null)
        {
            // Personne de service : le voyageur reçoit la même réponse qu'avant,
            // mais l'appel est gardé comme manqué pour être rappelé.
            await RecordMissedAsync(plan, guestId, cancellationToken);
            throw noOneOnDuty!;
        }

        db.GuestCalls.Add(call);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (IsOngoingCallConflict(error))
        {
            if (call.AnsweredByAgent)
            {
                // L'agent est déjà parti dans la salle : on la ferme.
                await agent.CloseRoomAsync(call);
            }
            // Double appui très rapide : les deux requêtes sont passées par
            // la vérification, la base n'en a gardé qu'une.
            throw new RuleException(RuleCode.CallInProgress, "Un appel est déjà en cours pour ce séjour.");
        }

        if (!call.AnsweredByAgent)
        {
            var ringingLine = call.Stage == RingStage.Primary ? plan.Line : plan.Backup!;
            await notifier.RingAsync(call, ringingLine.Name, call.Rings.Select(r => r.EmployeeId));
        }
        metrics.CallStarted();
        return (call, media.ForGuest(call));
    }

    public async Task<GuestCall> GetAsync(Guid guestId, Guid callId, CancellationToken cancellationToken) =>
        await db.GuestCalls.AsNoTracking().SingleOrDefaultAsync(c => c.Id == callId && c.CallerId == guestId, cancellationToken)
        ?? throw CallNotFound();

    public Task<List<GuestCall>> ListForStayAsync(Guid guestId, string reference, CancellationToken cancellationToken) =>
        db.GuestCalls.AsNoTracking()
            .Where(c => c.CallerId == guestId && c.ReservationReference == reference)
            .OrderByDescending(c => c.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

    /// <summary>
    /// Le voyageur décroche le rappel de l'hôtel : l'employé qui appelle est
    /// prévenu, le voyageur reçoit son accès à la voix.
    /// </summary>
    public async Task<(GuestCall Call, MediaAccess Media)> AnswerHotelCallAsync(Guid guestId, Guid callId, CancellationToken cancellationToken)
    {
        var (call, justAnswered) = await ConflictRetry.RunAsync(db, async () =>
        {
            var call = await LoadOwnAsync(guestId, callId, cancellationToken);
            var wasRinging = call.Status == CallStatus.Ringing;
            call.AnswerByGuest(guestId, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return (call, wasRinging);
        });

        if (justAnswered)
        {
            await notifier.AnsweredAsync(call);
            metrics.CallAnswered();
        }
        return (call, media.ForGuest(call));
    }

    /// <summary>Le voyageur refuse le rappel de l'hôtel. Pas de notification « manqué » : il l'a vu.</summary>
    public async Task<GuestCall> DeclineHotelCallAsync(Guid guestId, Guid callId, CancellationToken cancellationToken)
    {
        var (call, declined) = await ConflictRetry.RunAsync(db, async () =>
        {
            var call = await LoadOwnAsync(guestId, callId, cancellationToken);
            var declined = call.DeclineByGuest(guestId, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return (call, declined);
        });

        if (declined)
        {
            await notifier.EndedAsync(call);
        }
        return call;
    }

    private async Task<GuestCall> LoadOwnAsync(Guid guestId, Guid callId, CancellationToken cancellationToken) =>
        await db.GuestCalls.Include(c => c.Rings)
            .SingleOrDefaultAsync(c => c.Id == callId && c.CallerId == guestId, cancellationToken)
        ?? throw CallNotFound();

    public async Task<GuestCall> HangUpAsync(Guid guestId, Guid callId, CancellationToken cancellationToken)
    {
        var (call, wasRinging, wasAnswered, stillRinging) = await ConflictRetry.RunAsync(db, async () =>
        {
            var call = await db.GuestCalls.Include(c => c.Rings)
                .SingleOrDefaultAsync(c => c.Id == callId && c.CallerId == guestId, cancellationToken)
                ?? throw CallNotFound();
            var wasRinging = call.Status == CallStatus.Ringing;
            var wasAnswered = call.Status == CallStatus.Answered;
            var stillRinging = call.Rings.Where(r => r.DeclinedAt is null).Select(r => r.EmployeeId).ToList();

            call.HangUpByCaller(guestId, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return (call, wasRinging, wasAnswered, stillRinging);
        });

        if (wasRinging && call.Direction == CallDirection.HotelToGuest)
        {
            // Rappel de l'hôtel raccroché avant de décrocher : l'employé l'apprend.
            await notifier.EndedAsync(call);
        }
        else if (wasRinging)
        {
            await notifier.StopRingingAsync(call, stillRinging);
        }
        else if (wasAnswered)
        {
            await notifier.EndedAsync(call);
            if (call.AnsweredByAgent)
            {
                // L'agent quitte la salle tout de suite : chaque minute est facturée.
                await agent.CloseRoomAsync(call);
            }
        }
        return call;
    }

    /// <summary>
    /// Enregistre l'appel manqué « personne de service » et prévient les
    /// membres de la ligne connectés (s'il y en a, ils le voient tout de suite).
    /// </summary>
    /// <remarks>
    /// Les limites anti-abus ont déjà été vérifiées dans <c>PlanAsync</c> :
    /// ces appels comptent dans les tentatives, un voyageur ne peut donc pas
    /// en créer à volonté.
    /// </remarks>
    private async Task RecordMissedAsync(CallPlan plan, Guid guestId, CancellationToken cancellationToken)
    {
        var missed = GuestCall.MissedWithNoOneOnDuty(plan.Stay, plan.Line, guestId, plan.Now);
        db.GuestCalls.Add(missed);
        // Le push « appel manqué » part avec l'appel (même enregistrement).
        db.Outbox.Add(PushCommands.ForMissedCall(missed, plan.Now));
        await db.SaveChangesAsync(cancellationToken);
        await notifier.MissedAsync(missed, plan.Line.Members.Select(m => m.EmployeeId));
        metrics.CallMissed();
    }

    /// <summary>Fait sonner l'équipe ; sans personne de service, rend le refus au lieu de le lever.</summary>
    private static (GuestCall? Call, RuleException? NoOneOnDuty) TryRingTeam(CallPlan plan, Guid guestId)
    {
        try
        {
            return (plan.Start(guestId), null);
        }
        catch (RuleException rule) when (rule.Code == RuleCode.NoOneOnDuty)
        {
            return (null, rule);
        }
    }

    /// <summary>Tout ce qu'il faut savoir avant de faire sonner, règles vérifiées.</summary>
    private sealed record CallPlan(
        StayContext Stay,
        CallLine Line,
        IReadOnlyList<Guid> LineTargets,
        CallLine? Backup,
        IReadOnlyList<Guid> BackupTargets,
        DateTimeOffset Now)
    {
        public GuestCall Start(Guid guestId) => GuestCall.Start(
            Stay, Line, guestId, LineTargets, BackupTargets, Backup?.RingTimeout ?? CallLine.DefaultRingTimeout, Now);
    }

    private async Task<CallPlan> PlanAsync(Guid guestId, string reference, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        var stay = await stays.FindForGuestAsync(guestId, reference, cancellationToken)
            ?? throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");

        if (!ContactWindow.IsOpen(stay, now))
        {
            throw new RuleException(RuleCode.OutsideContactWindow,
                $"Vous pourrez appeler l'hôtel à partir de {ContactWindow.DaysBeforeArrival} jours avant votre arrivée, et jusqu'à votre départ.");
        }

        var line = await db.CallLines.Include(l => l.Members)
            .SingleOrDefaultAsync(l => l.EstablishmentId == stay.EstablishmentId && l.IsGuestEntry, cancellationToken)
            ?? throw new RuleException(RuleCode.NoGuestLine, "Cet hôtel ne prend pas encore les appels dans l'application.");

        var since = now - CallLimits.AttemptsWindow;
        // Seuls les appels du voyageur comptent : les rappels de l'hôtel ne lui retirent aucun essai.
        var recentAttempts = await db.GuestCalls.CountAsync(
            c => c.CallerId == guestId && c.Direction == CallDirection.GuestToHotel && c.CreatedAt >= since, cancellationToken);
        var hasOngoing = await db.GuestCalls.AnyAsync(
            c => c.ReservationReference == stay.Reference && (c.Status == CallStatus.Ringing || c.Status == CallStatus.Answered),
            cancellationToken);
        CallLimits.EnsureCanStart(recentAttempts, hasOngoing);

        var lineTargets = await targets.OnDutyAsync(line, now, cancellationToken);
        var backup = await targets.LineAsync(stay.EstablishmentId, line.BackupLineId, cancellationToken);
        var backupTargets = await targets.OnDutyAsync(backup, now, cancellationToken);

        return new CallPlan(stay, line, lineTargets, backup, backupTargets, now);
    }

    private static bool IsOngoingCallConflict(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && postgres.ConstraintName == "ux_guest_call_one_ongoing_per_reservation";

    private static RuleException CallNotFound() => new(RuleCode.CallNotFound, "Appel introuvable.");
}
