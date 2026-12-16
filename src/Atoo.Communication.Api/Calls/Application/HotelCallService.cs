using Atoo.Communication.Api.Calls.Agent;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Media;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Operations;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>
/// Ce que fait un employé sur les appels de SON hôtel. Chaque lecture est
/// filtrée par l'hôtel du jeton : un appel d'un autre hôtel est
/// « introuvable », jamais « interdit ».
/// </summary>
public sealed class HotelCallService(
    CommunicationDbContext db,
    RingProgression progression,
    ICallNotifier notifier,
    LiveKitTokenIssuer media,
    IStayDirectory stays,
    IHotelDirectory hotels,
    TimeProvider clock,
    CommunicationMetrics metrics)
{
    public const int ListLimit = 100;

    /// <summary>
    /// « Appeler dans l'appli » depuis un appel à rappeler : le téléphone du
    /// voyageur sonne, l'employé entre tout de suite dans la salle (il entend
    /// la tonalité d'attente côté Business).
    /// </summary>
    /// <remarks>
    /// Mêmes garde-fous que l'appel du voyageur, dans l'autre sens : l'appel
    /// rappelé doit être de cet hôtel, l'employé membre de la ligne appelée,
    /// le séjour dans sa période de contact (3 jours avant l'arrivée → départ),
    /// aucun autre appel en cours avec ce séjour, et au plus
    /// <see cref="CallLimits.MaxCallbacksPerWindow"/> rappels en 10 minutes.
    /// </remarks>
    public async Task<(GuestCall Call, MediaAccess Media)> CallBackAsync(
        Guid hotelId, Guid employeeId, Guid callId, CancellationToken cancellationToken)
    {
        // Le nom de l'hôtel sert seulement au texte de la notification : lu
        // avant la transaction, et sans bloquer l'appel s'il manque.
        var hotelName = (await hotels.FindAsync(hotelId, cancellationToken))?.Name;

        GuestCall outgoing;
        try
        {
            outgoing = await ConflictRetry.RunAsync(db, async () =>
            {
                var missed = await LoadAsync(hotelId, callId, cancellationToken);
                await EnsureLineMemberAsync(missed, employeeId, cancellationToken);

                var now = clock.GetUtcNow();
                var stay = await stays.FindForGuestAsync(missed.CallerId, missed.ReservationReference, cancellationToken)
                    ?? throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");
                if (!ContactWindow.IsOpen(stay, now))
                {
                    throw new RuleException(RuleCode.OutsideContactWindow,
                        "Ce séjour n'est plus dans la période où l'on peut appeler le client dans l'appli.");
                }

                var since = now - CallLimits.AttemptsWindow;
                var recentCallbacks = await db.GuestCalls.CountAsync(
                    c => c.ReservationReference == stay.Reference && c.Direction == CallDirection.HotelToGuest && c.CreatedAt >= since,
                    cancellationToken);
                var hasOngoing = await db.GuestCalls.AnyAsync(
                    c => c.ReservationReference == stay.Reference && (c.Status == CallStatus.Ringing || c.Status == CallStatus.Answered),
                    cancellationToken);
                CallLimits.EnsureCanCallBack(recentCallbacks, hasOngoing);

                var call = GuestCall.CallBack(missed, stay, employeeId, hotelName, now);
                db.GuestCalls.Add(call);
                // Le push qui fait sonner part avec l'appel (même enregistrement) : les deux, ou aucun.
                db.Outbox.Add(PushCommands.ForIncomingCall(call, now));
                await db.SaveChangesAsync(cancellationToken);
                return call;
            });
        }
        catch (DbUpdateException error) when (IsOngoingCallConflict(error))
        {
            // Le voyageur appelait au même instant (ou un collègue rappelait) :
            // la base n'a gardé qu'un appel vivant pour ce séjour.
            throw new RuleException(RuleCode.CallInProgress, "Un appel est déjà en cours avec ce client.");
        }

        await notifier.IncomingAsync(outgoing);
        metrics.CallStarted();
        return (outgoing, media.ForStaff(outgoing, employeeId));
    }

    /// <summary>
    /// « Appeler » depuis la fiche d'une réservation : le téléphone du
    /// voyageur sonne dans l'appli, l'employé entre tout de suite dans la salle.
    /// </summary>
    /// <remarks>
    /// Garde-fous : la réservation est de cet hôtel (sinon « introuvable »),
    /// confirmée, le voyageur a un compte Atoo (sinon <see cref="RuleCode.GuestWithoutApp"/>,
    /// Business passe alors par le téléphone), le séjour est en cours ou à venir
    /// (<see cref="ContactWindow.IsOpenForHotel"/>), l'hôtel a une ligne pour
    /// les voyageurs, aucun autre appel n'est en cours avec ce séjour et au plus
    /// <see cref="CallLimits.MaxCallbacksPerWindow"/> appels de l'hôtel en 10 minutes
    /// (rappels compris). La permission <c>calls.answer</c> est exigée par la route.
    /// </remarks>
    public async Task<(GuestCall Call, MediaAccess Media)> CallGuestAsync(
        Guid hotelId, Guid employeeId, string reference, CancellationToken cancellationToken)
    {
        var hotelName = (await hotels.FindAsync(hotelId, cancellationToken))?.Name;

        GuestCall outgoing;
        try
        {
            outgoing = await ConflictRetry.RunAsync(db, async () =>
            {
                var found = await stays.FindForHotelAsync(hotelId, reference, cancellationToken)
                    ?? throw new RuleException(RuleCode.StayNotFound, "Réservation introuvable.");
                var (stay, guestId) = found;
                if (guestId is not { } guest)
                {
                    throw new RuleException(RuleCode.GuestWithoutApp, "Ce client n'a pas l'appli Atoo : appelez son numéro.");
                }

                var now = clock.GetUtcNow();
                if (!ContactWindow.IsOpenForHotel(stay, now))
                {
                    throw new RuleException(RuleCode.OutsideContactWindow,
                        "Ce séjour est terminé : on ne peut plus appeler le client dans l'appli.");
                }

                var lineId = await db.CallLines
                    .Where(l => l.EstablishmentId == hotelId && l.IsGuestEntry)
                    .Select(l => (Guid?)l.Id)
                    .SingleOrDefaultAsync(cancellationToken)
                    ?? throw new RuleException(RuleCode.NoGuestLine, "Cet hôtel ne prend pas encore les appels dans l'application.");

                var since = now - CallLimits.AttemptsWindow;
                var recentCalls = await db.GuestCalls.CountAsync(
                    c => c.ReservationReference == stay.Reference && c.Direction == CallDirection.HotelToGuest && c.CreatedAt >= since,
                    cancellationToken);
                var hasOngoing = await db.GuestCalls.AnyAsync(
                    c => c.ReservationReference == stay.Reference && (c.Status == CallStatus.Ringing || c.Status == CallStatus.Answered),
                    cancellationToken);
                CallLimits.EnsureCanCallBack(recentCalls, hasOngoing);

                var call = GuestCall.CallGuest(stay, lineId, guest, employeeId, hotelName, now);
                db.GuestCalls.Add(call);
                // Le push qui fait sonner part avec l'appel (même enregistrement) : les deux, ou aucun.
                db.Outbox.Add(PushCommands.ForIncomingCall(call, now));
                await db.SaveChangesAsync(cancellationToken);
                return call;
            });
        }
        catch (DbUpdateException error) when (IsOngoingCallConflict(error))
        {
            throw new RuleException(RuleCode.CallInProgress, "Un appel est déjà en cours avec ce client.");
        }

        await notifier.IncomingAsync(outgoing);
        metrics.CallStarted();
        return (outgoing, media.ForStaff(outgoing, employeeId));
    }

    public Task<List<GuestCall>> ListAsync(Guid hotelId, CallStatus? status, CancellationToken cancellationToken) =>
        db.GuestCalls.AsNoTracking()
            .Include(c => c.Rings)
            .Where(c => c.EstablishmentId == hotelId && (status == null || c.Status == status))
            .OrderByDescending(c => c.CreatedAt)
            .Take(ListLimit)
            .ToListAsync(cancellationToken);

    public async Task<(GuestCall Call, MediaAccess Media)> AnswerAsync(Guid hotelId, Guid employeeId, Guid callId, CancellationToken cancellationToken)
    {
        var call = await ConflictRetry.RunAsync(db, async () =>
        {
            var call = await LoadAsync(hotelId, callId, cancellationToken);
            call.Answer(employeeId, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return call;
        });

        // Les autres postes arrêtent de sonner, le voyageur sait qu'on a décroché.
        var others = call.Rings.Where(r => r.EmployeeId != employeeId && r.DeclinedAt is null).Select(r => r.EmployeeId);
        await notifier.StopRingingAsync(call, others);
        await notifier.AnsweredAsync(call);
        metrics.CallAnswered();
        return (call, media.ForStaff(call, employeeId));
    }

    public Task<GuestCall> DeclineAsync(Guid hotelId, Guid employeeId, Guid callId, CancellationToken cancellationToken) =>
        ConflictRetry.RunAsync(db, async () =>
        {
            var call = await LoadAsync(hotelId, callId, cancellationToken);
            var now = clock.GetUtcNow();
            call.Decline(employeeId, now);

            // Tout le monde a refusé : on n'attend pas la fin du délai.
            if (call.EveryoneDeclined)
            {
                await progression.AdvanceAsync(call, now, cancellationToken);
            }
            else
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            return call;
        });

    public async Task<GuestCall> HangUpAsync(Guid hotelId, Guid employeeId, Guid callId, CancellationToken cancellationToken)
    {
        var (call, ended) = await ConflictRetry.RunAsync(db, async () =>
        {
            var call = await LoadAsync(hotelId, callId, cancellationToken);
            var wasAnswered = call.Status == CallStatus.Answered;
            var wasRinging = call.Status == CallStatus.Ringing;
            var now = clock.GetUtcNow();
            call.HangUpByStaff(employeeId, now);

            // Rappel annulé avant le décroché : le téléphone du voyageur doit
            // se taire, même appli fermée (push enregistré avec l'appel).
            var cancelledCallback = wasRinging && call.Status == CallStatus.Cancelled;
            if (cancelledCallback)
            {
                db.Outbox.Add(PushCommands.ForCallEnded(call, now));
            }
            await db.SaveChangesAsync(cancellationToken);
            return (call, (wasAnswered && call.Status == CallStatus.Ended) || cancelledCallback);
        });

        if (ended)
        {
            await notifier.EndedAsync(call);
        }
        return call;
    }

    public Task<GuestCall> ClaimCallbackAsync(Guid hotelId, Guid employeeId, Guid callId, CancellationToken cancellationToken) =>
        OnCallbackAsync(hotelId, employeeId, callId, (call, now) => call.ClaimCallback(employeeId, now), cancellationToken);

    public Task<GuestCall> CompleteCallbackAsync(Guid hotelId, Guid employeeId, Guid callId, CancellationToken cancellationToken) =>
        OnCallbackAsync(hotelId, employeeId, callId, (call, now) => call.CompleteCallback(employeeId, now), cancellationToken);

    /// <summary>Le rappel revient aux membres de la ligne appelée.</summary>
    private Task<GuestCall> OnCallbackAsync(
        Guid hotelId, Guid employeeId, Guid callId, Action<GuestCall, DateTimeOffset> act, CancellationToken cancellationToken) =>
        ConflictRetry.RunAsync(db, async () =>
        {
            var call = await LoadAsync(hotelId, callId, cancellationToken);
            await EnsureLineMemberAsync(call, employeeId, cancellationToken);

            act(call, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return call;
        });

    private async Task EnsureLineMemberAsync(GuestCall call, Guid employeeId, CancellationToken cancellationToken)
    {
        var isLineMember = await db.CallLines
            .Where(l => l.Id == call.LineId)
            .SelectMany(l => l.Members)
            .AnyAsync(m => m.EmployeeId == employeeId, cancellationToken);
        if (!isLineMember)
        {
            throw new RuleException(RuleCode.NotCallParticipant, "Ce rappel revient aux membres de la ligne appelée.");
        }
    }

    private static bool IsOngoingCallConflict(DbUpdateException error) =>
        error.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation } postgres
        && postgres.ConstraintName == "ux_guest_call_one_ongoing_per_reservation";

    private async Task<GuestCall> LoadAsync(Guid hotelId, Guid callId, CancellationToken cancellationToken) =>
        await db.GuestCalls.Include(c => c.Rings)
            .SingleOrDefaultAsync(c => c.Id == callId && c.EstablishmentId == hotelId, cancellationToken)
        ?? throw new RuleException(RuleCode.CallNotFound, "Appel introuvable.");
}
