using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Operations;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>
/// Fait avancer la sonnerie d'un appel (bascule vers la ligne de secours, ou
/// appel manqué) et prévient les bons postes. Utilisé par le minuteur
/// (délai écoulé) et par le refus (tout le monde a refusé).
/// </summary>
public sealed class RingProgression(CommunicationDbContext db, RingTargets targets, ICallNotifier notifier, CommunicationMetrics metrics)
{
    /// <param name="call">Appel suivi par le contexte, sonneries chargées.</param>
    public async Task AdvanceAsync(GuestCall call, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var line = await targets.LineAsync(call.EstablishmentId, call.LineId, cancellationToken)
            ?? throw new InvalidOperationException($"Ligne {call.LineId} introuvable pour l'appel {call.Id}.");
        var backup = await targets.LineAsync(call.EstablishmentId, line.BackupLineId, cancellationToken);
        var backupTargets = await targets.OnDutyAsync(backup, now, cancellationToken);
        var stillRinging = call.Rings.Where(r => r.DeclinedAt is null).Select(r => r.EmployeeId).ToList();

        var result = call.AdvanceRinging(backupTargets, backup?.RingTimeout ?? CallLine.DefaultRingTimeout, now);
        if (result == RingAdvance.None)
        {
            return;
        }

        if (result == RingAdvance.Missed)
        {
            // Le push « appel manqué » est enregistré avec l'appel : les deux, ou aucun.
            db.Outbox.Add(PushCommands.ForMissedCall(call, now));
        }

        // Enregistrer AVANT de prévenir : on n'annonce jamais un état que la
        // base n'a pas accepté (un décroché concurrent a pu gagner entre-temps).
        await db.SaveChangesAsync(cancellationToken);

        if (result == RingAdvance.Escalated)
        {
            var newlyRinging = call.Rings.Where(r => r.Stage == RingStage.Backup).Select(r => r.EmployeeId);
            await notifier.RingAsync(call, backup!.Name, newlyRinging);
            return;
        }

        await notifier.StopRingingAsync(call, stillRinging);
        await notifier.EndedAsync(call);
        await notifier.MissedAsync(call, line.Members.Select(m => m.EmployeeId));
        metrics.CallMissed();
    }
}
