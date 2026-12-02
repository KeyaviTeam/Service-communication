using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>
/// Configuration d'un hôtel (lignes, postes autorisés) et prise de service
/// des employés. Toujours bornée à l'hôtel du jeton.
/// </summary>
public sealed class HotelSetupService(CommunicationDbContext db, TimeProvider clock)
{
    /// <summary>Réglages d'une ligne, tels que saisis dans Business.</summary>
    public sealed record LineSettings(string Name, bool IsGuestEntry, int RingTimeoutSeconds, Guid? BackupLineId);

    // ------------------------------------------------------------- Lignes

    public Task<List<CallLine>> ListLinesAsync(Guid hotelId, CancellationToken cancellationToken) =>
        db.CallLines.AsNoTracking().Include(l => l.Members)
            .Where(l => l.EstablishmentId == hotelId)
            .OrderBy(l => l.Name)
            .ToListAsync(cancellationToken);

    public async Task<CallLine> CreateLineAsync(Guid hotelId, LineSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var line = CallLine.Create(hotelId, settings.Name, isGuestEntry: false, TimeSpan.FromSeconds(settings.RingTimeoutSeconds), now);
        db.CallLines.Add(line);
        await ApplyAsync(hotelId, line, settings, now, cancellationToken);
        return line;
    }

    public async Task<CallLine> UpdateLineAsync(Guid hotelId, Guid lineId, LineSettings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var line = await LoadLineAsync(hotelId, lineId, cancellationToken);
        line.Rename(settings.Name, now);
        line.SetRingTimeout(TimeSpan.FromSeconds(settings.RingTimeoutSeconds), now);
        await ApplyAsync(hotelId, line, settings, now, cancellationToken);
        return line;
    }

    public async Task<CallLine> SetMembersAsync(Guid hotelId, Guid lineId, IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken)
    {
        // Les identifiants viennent du service Authentification, que ce
        // service ne peut pas interroger. Ajouter un employé d'un autre hôtel
        // ne lui ouvre rien : il ne peut prendre son service que sur un poste
        // de SON hôtel, avec un jeton de SON hôtel.
        var line = await LoadLineAsync(hotelId, lineId, cancellationToken);
        line.ReplaceMembers(employeeIds, clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return line;
    }

    /// <summary>Secours et ligne d'entrée, puis enregistrement.</summary>
    private async Task ApplyAsync(Guid hotelId, CallLine line, LineSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var backup = settings.BackupLineId is { } backupId
            ? await db.CallLines.SingleOrDefaultAsync(l => l.Id == backupId && l.EstablishmentId == hotelId, cancellationToken)
              ?? throw new RuleException(RuleCode.LineNotFound, "Ligne de secours introuvable.")
            : null;
        line.SetBackup(backup, now);

        // Changer de ligne d'entrée se fait en deux temps, dans une seule
        // transaction : d'abord retirer l'ancienne, puis poser la nouvelle.
        // Dans l'autre ordre, l'index « une seule ligne d'entrée par hôtel »
        // refuserait l'état intermédiaire.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        if (settings.IsGuestEntry && !line.IsGuestEntry)
        {
            var previous = await db.CallLines
                .Where(l => l.EstablishmentId == hotelId && l.IsGuestEntry && l.Id != line.Id)
                .ToListAsync(cancellationToken);
            previous.ForEach(l => l.SetGuestEntry(false, now));
            await db.SaveChangesAsync(cancellationToken);
        }
        line.SetGuestEntry(settings.IsGuestEntry, now);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<CallLine> LoadLineAsync(Guid hotelId, Guid lineId, CancellationToken cancellationToken) =>
        await db.CallLines.Include(l => l.Members)
            .SingleOrDefaultAsync(l => l.Id == lineId && l.EstablishmentId == hotelId, cancellationToken)
        ?? throw new RuleException(RuleCode.LineNotFound, "Ligne introuvable.");

    // ------------------------------------------------------ Postes autorisés

    public Task<List<CallDevice>> ListDevicesAsync(Guid hotelId, CancellationToken cancellationToken) =>
        db.CallDevices.AsNoTracking()
            .Where(d => d.EstablishmentId == hotelId)
            .OrderBy(d => d.Label)
            .ToListAsync(cancellationToken);

    public async Task<(CallDevice Device, string Secret)> RegisterDeviceAsync(Guid hotelId, Guid registeredBy, string label, CancellationToken cancellationToken)
    {
        var (device, secret) = CallDevice.Register(hotelId, label, registeredBy, clock.GetUtcNow());
        db.CallDevices.Add(device);
        await db.SaveChangesAsync(cancellationToken);
        return (device, secret);
    }

    /// <summary>Révoque un poste et arrête aussitôt les services ouverts dessus.</summary>
    public async Task<CallDevice> RevokeDeviceAsync(Guid hotelId, Guid revokedBy, Guid deviceId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var device = await db.CallDevices.SingleOrDefaultAsync(d => d.Id == deviceId && d.EstablishmentId == hotelId, cancellationToken)
            ?? throw new RuleException(RuleCode.DeviceNotFound, "Poste introuvable.");
        device.Revoke(revokedBy, now);

        var openSessions = await db.DutySessions.Where(s => s.DeviceId == deviceId && s.EndedAt == null).ToListAsync(cancellationToken);
        openSessions.ForEach(s => s.End(DutyEndReason.DeviceRevoked, now));

        await db.SaveChangesAsync(cancellationToken);
        return device;
    }

    // ------------------------------------------------------------- Service

    /// <summary>
    /// « Je prends les appels » depuis ce poste. Un service déjà ouvert
    /// ailleurs est clos : on ne sonne que sur un poste à la fois.
    /// </summary>
    public async Task<DutySession> StartDutyAsync(Guid hotelId, Guid employeeId, Guid? deviceId, string? deviceSecret, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();

        // Poste inconnu, d'un autre hôtel, révoqué ou mauvais secret : une
        // seule et même réponse, qui n'aide pas à deviner lequel.
        var device = deviceId is null
            ? null
            : await db.CallDevices.SingleOrDefaultAsync(d => d.Id == deviceId && d.EstablishmentId == hotelId, cancellationToken);
        if (device is null || !device.Accepts(deviceSecret))
        {
            throw new RuleException(RuleCode.DeviceNotAuthorized, "Ce poste n'est pas autorisé à recevoir les appels de l'hôtel.");
        }

        // Clore l'ancien service avant d'ouvrir le nouveau, dans une seule
        // transaction (l'index « un seul service ouvert » l'exige).
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var previous = await OpenSessionsAsync(hotelId, employeeId, cancellationToken);
        previous.ForEach(s => s.End(DutyEndReason.Replaced, now));
        await db.SaveChangesAsync(cancellationToken);

        var duty = DutySession.Start(employeeId, device, now);
        db.DutySessions.Add(duty);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return duty;
    }

    public async Task<DutySession> HeartbeatAsync(Guid hotelId, Guid employeeId, CancellationToken cancellationToken)
    {
        var duty = (await OpenSessionsAsync(hotelId, employeeId, cancellationToken)).FirstOrDefault()
            ?? throw new RuleException(RuleCode.DutyNotActive, "Vous n'êtes pas de service : reprenez votre service.");
        duty.Heartbeat(clock.GetUtcNow());
        await db.SaveChangesAsync(cancellationToken);
        return duty;
    }

    public async Task EndDutyAsync(Guid hotelId, Guid employeeId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var open = await OpenSessionsAsync(hotelId, employeeId, cancellationToken);
        open.ForEach(s => s.End(DutyEndReason.Manual, now));
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Le service en cours de l'employé, ou <c>null</c> s'il n'est pas de service.</summary>
    public async Task<DutySession?> CurrentDutyAsync(Guid hotelId, Guid employeeId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var open = await OpenSessionsAsync(hotelId, employeeId, cancellationToken);
        return open.FirstOrDefault(s => s.IsActive(now));
    }

    private Task<List<DutySession>> OpenSessionsAsync(Guid hotelId, Guid employeeId, CancellationToken cancellationToken) =>
        db.DutySessions
            .Where(s => s.EstablishmentId == hotelId && s.EmployeeId == employeeId && s.EndedAt == null)
            .OrderByDescending(s => s.StartedAt)
            .ToListAsync(cancellationToken);
}
