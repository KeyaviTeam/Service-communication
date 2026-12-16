using Atoo.Communication.Api.Calls.Agent;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Operations;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>
/// Fait avancer la sonnerie d'un appel (bascule vers la ligne de secours, ou
/// réceptionniste virtuel, ou appel manqué) et prévient les bons postes. Utilisé par le minuteur
/// (délai écoulé) et par le refus (tout le monde a refusé).
/// </summary>
public sealed class RingProgression(
    CommunicationDbContext db,
    RingTargets targets,
    ICallNotifier notifier,
    AgentHandOff agent,
    IStayDirectory stays,
    CommunicationMetrics metrics)
{
    /// <param name="call">Appel suivi par le contexte, sonneries chargées.</param>
    public async Task AdvanceAsync(GuestCall call, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (call.Direction == CallDirection.HotelToGuest)
        {
            await ExpireHotelCallAsync(call, now, cancellationToken);
            return;
        }

        var line = await targets.LineAsync(call.EstablishmentId, call.LineId, cancellationToken)
            ?? throw new InvalidOperationException($"Ligne {call.LineId} introuvable pour l'appel {call.Id}.");
        var backup = await targets.LineAsync(call.EstablishmentId, line.BackupLineId, cancellationToken);
        var backupTargets = await targets.OnDutyAsync(backup, now, cancellationToken);
        var stillRinging = call.Rings.Where(r => r.DeclinedAt is null).Select(r => r.EmployeeId).ToList();

        // Le domaine décide s'il est temps de passer la main à l'agent (après le secours).
        var receptionist = await agent.ActiveForAsync(call.EstablishmentId, cancellationToken);

        var result = call.AdvanceRinging(backupTargets, backup?.RingTimeout ?? CallLine.DefaultRingTimeout, now, agentTakesOver: receptionist is not null);
        if (result == RingAdvance.None)
        {
            return;
        }

        if (result == RingAdvance.HandedToAgent)
        {
            var stay = await stays.FindForGuestAsync(call.CallerId, call.ReservationReference, cancellationToken);
            var sent = stay is not null && await agent.TrySendAsync(call, stay, receptionist!.Notes, cancellationToken);
            if (sent)
            {
                await SaveOrCloseRoomAsync(call, cancellationToken);
                await notifier.StopRingingAsync(call, stillRinging);
                await notifier.AnsweredAsync(call);
                return;
            }
            // Agent injoignable (ou séjour disparu) : appel manqué, comme avant l'option.
            call.AgentUnavailable(now);
            result = RingAdvance.Missed;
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

    /// <summary>
    /// Rappel de l'hôtel resté sans réponse : le voyageur reçoit « Appel
    /// manqué » (notification ordinaire, avec Rappeler), l'employé apprend que
    /// ça ne sonne plus. L'appel d'origine reste dans « à rappeler ».
    /// </summary>
    private async Task ExpireHotelCallAsync(GuestCall call, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (call.AdvanceRinging([], CallLine.DefaultRingTimeout, now) != RingAdvance.Missed)
        {
            return;
        }
        db.Outbox.Add(PushCommands.ForHotelMissedCall(call, now));
        await db.SaveChangesAsync(cancellationToken);
        await notifier.EndedAsync(call);
    }

    /// <summary>
    /// Enregistre l'appel pris par l'agent. Si un employé a décroché entre-temps
    /// (la base refuse), la salle de l'agent est fermée et l'erreur remonte :
    /// le minuteur relira l'appel, déjà décroché.
    /// </summary>
    private async Task SaveOrCloseRoomAsync(GuestCall call, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            await agent.CloseRoomAsync(call);
            throw;
        }
    }
}
