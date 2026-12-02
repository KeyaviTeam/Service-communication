using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>
/// « Qui doit sonner sur cette ligne, maintenant ? »
/// </summary>
/// <remarks>
/// La base ne fait que dégrossir (services ouverts des membres de la ligne,
/// dans cet hôtel). La décision « ce poste peut-il sonner » reste celle du
/// domaine (<see cref="DutySession.IsRingable"/>) : la règle des 90 s et des
/// 12 h n'est écrite qu'à un seul endroit.
/// </remarks>
public sealed class RingTargets(CommunicationDbContext db)
{
    /// <param name="line">Ligne avec ses membres chargés, ou <c>null</c> (aucune ligne : personne).</param>
    public async Task<IReadOnlyList<Guid>> OnDutyAsync(CallLine? line, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (line is null || line.Members.Count == 0)
        {
            return [];
        }

        var members = line.Members.Select(m => m.EmployeeId).ToList();
        var openSessions = await db.DutySessions
            .Where(d => d.EstablishmentId == line.EstablishmentId && d.EndedAt == null && members.Contains(d.EmployeeId))
            .ToListAsync(cancellationToken);

        // Défense en profondeur : révoquer un poste clôt ses services, mais on
        // revérifie quand même qu'aucun poste révoqué ne sonne.
        var deviceIds = openSessions.Select(s => s.DeviceId).Distinct().ToList();
        var revokedDevices = await db.CallDevices
            .Where(d => deviceIds.Contains(d.Id) && d.RevokedAt != null)
            .Select(d => d.Id)
            .ToListAsync(cancellationToken);

        return [.. openSessions
            .Where(s => s.IsRingable(now) && !revokedDevices.Contains(s.DeviceId))
            .Select(s => s.EmployeeId)
            .Distinct()];
    }

    /// <summary>Une ligne de l'hôtel avec ses membres, ou <c>null</c>.</summary>
    public Task<CallLine?> LineAsync(Guid hotelId, Guid? lineId, CancellationToken cancellationToken) =>
        lineId is null
            ? Task.FromResult<CallLine?>(null)
            : db.CallLines.Include(l => l.Members)
                .SingleOrDefaultAsync(l => l.Id == lineId && l.EstablishmentId == hotelId, cancellationToken);
}
