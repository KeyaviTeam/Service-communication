using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Media;
using Atoo.Communication.Api.Calls.Realtime;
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
    TimeProvider clock,
    CommunicationMetrics metrics)
{
    public const int ListLimit = 100;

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
            call.HangUpByStaff(employeeId, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return (call, wasAnswered && call.Status == CallStatus.Ended);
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
            var isLineMember = await db.CallLines
                .Where(l => l.Id == call.LineId)
                .SelectMany(l => l.Members)
                .AnyAsync(m => m.EmployeeId == employeeId, cancellationToken);
            if (!isLineMember)
            {
                throw new RuleException(RuleCode.NotCallParticipant, "Ce rappel revient aux membres de la ligne appelée.");
            }

            act(call, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
            return call;
        });

    private async Task<GuestCall> LoadAsync(Guid hotelId, Guid callId, CancellationToken cancellationToken) =>
        await db.GuestCalls.Include(c => c.Rings)
            .SingleOrDefaultAsync(c => c.Id == callId && c.EstablishmentId == hotelId, cancellationToken)
        ?? throw new RuleException(RuleCode.CallNotFound, "Appel introuvable.");
}
