using Atoo.Communication.Api.Calls.Agent;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>
/// Ce qui doit arriver sans que personne n'agisse : la sonnerie qui expire
/// (bascule, réceptionniste virtuel ou appel manqué), la conversation qui
/// dépasse 30 minutes (10 avec le réceptionniste virtuel).
/// </summary>
/// <remarks>
/// Sûr même avec plusieurs instances du service en parallèle : si deux
/// instances traitent le même appel, la base refuse la seconde écriture
/// (colonne <c>xmin</c>), et la seconde instance voit alors l'appel déjà
/// traité.
/// </remarks>
public sealed partial class CallTimeouts(
    CommunicationDbContext db,
    RingProgression progression,
    ICallNotifier notifier,
    AgentHandOff agent,
    TimeProvider clock,
    ILogger<CallTimeouts> logger)
{
    /// <summary>Appels traités par passage : un pic ne bloque pas le minuteur.</summary>
    private const int BatchSize = 100;

    public async Task ProcessDueAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        var expiredRinging = await db.GuestCalls
            .Where(c => c.Status == CallStatus.Ringing && c.RingDeadline <= now)
            .OrderBy(c => c.RingDeadline)
            .Select(c => c.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        foreach (var callId in expiredRinging)
        {
            await ForEachCallAsync(callId, async call =>
            {
                await progression.AdvanceAsync(call, now, cancellationToken);
                return true;
            }, cancellationToken);
        }

        var tooLongSince = now - GuestCall.MaxDuration;
        var agentTooLongSince = now - GuestCall.AgentMaxDuration;
        var tooLong = await db.GuestCalls
            .Where(c => c.Status == CallStatus.Answered
                && (c.AnsweredAt <= tooLongSince || (c.AnsweredByAgent && c.AnsweredAt <= agentTooLongSince)))
            .OrderBy(c => c.AnsweredAt)
            .Select(c => c.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        foreach (var callId in tooLong)
        {
            await ForEachCallAsync(callId, async call =>
            {
                if (!call.EndIfTooLong(now))
                {
                    return false;
                }
                await db.SaveChangesAsync(cancellationToken);
                await notifier.EndedAsync(call);
                if (call.AnsweredByAgent)
                {
                    await agent.CloseRoomAsync(call);
                }
                return true;
            }, cancellationToken);
        }
    }

    /// <summary>
    /// Traite un appel isolément : l'échec d'un appel (base momentanément
    /// indisponible, conflit répété) ne doit pas bloquer les autres. Il sera
    /// repris au passage suivant, une seconde plus tard.
    /// </summary>
    private async Task ForEachCallAsync(Guid callId, Func<GuestCall, Task<bool>> handle, CancellationToken cancellationToken)
    {
        try
        {
            await ConflictRetry.RunAsync(db, async () =>
            {
                var call = await db.GuestCalls.Include(c => c.Rings).SingleAsync(c => c.Id == callId, cancellationToken);
                return await handle(call);
            });
        }
        catch (Exception error) when (error is DbUpdateException or InvalidOperationException)
        {
            LogCallFailed(logger, callId, error);
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Minuteur : l'appel {CallId} n'a pas pu être traité, nouvel essai au prochain passage.")]
    private static partial void LogCallFailed(ILogger logger, Guid callId, Exception error);
}

/// <summary>Lance <see cref="CallTimeouts"/> chaque seconde.</summary>
public sealed partial class RingingTimer(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RingingTimer> logger) : BackgroundService
{
    /// <summary>Précision de la sonnerie : une seconde de plus ou de moins ne s'entend pas.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Period, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<CallTimeouts>().ProcessDueAsync(stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Base injoignable, par exemple : on journalise et on réessaie
                // à la seconde suivante, sans arrêter le minuteur.
                LogPassFailed(logger, error);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Minuteur des appels : passage en échec.")]
    private static partial void LogPassFailed(ILogger logger, Exception error);
}
