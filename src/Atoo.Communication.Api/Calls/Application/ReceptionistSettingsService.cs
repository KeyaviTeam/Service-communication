using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Atoo.Communication.Api.Calls.Application;

/// <summary>
/// Réglage du réceptionniste virtuel d'un hôtel, lu et enregistré depuis
/// Business (onglet Appels › Réceptionniste virtuel). Toujours borné à
/// l'hôtel du jeton : l'identifiant d'hôtel vient de la politique d'accès,
/// jamais du corps de la requête.
/// </summary>
public sealed class ReceptionistSettingsService(CommunicationDbContext db, TimeProvider clock)
{
    /// <summary>Réglage choisi dans Business.</summary>
    public sealed record Settings(bool Enabled, ReceptionistMode Mode, TimeOnly? TeamOffFrom, TimeOnly? TeamOffUntil, string? Notes);

    /// <summary>Réglage de l'hôtel ; désactivé s'il n'a encore rien enregistré (rien n'est écrit en base).</summary>
    public async Task<VirtualReceptionist> GetAsync(Guid hotelId, CancellationToken cancellationToken) =>
        await db.VirtualReceptionists.AsNoTracking().SingleOrDefaultAsync(r => r.EstablishmentId == hotelId, cancellationToken)
        ?? VirtualReceptionist.DisabledFor(hotelId, clock.GetUtcNow());

    /// <summary>Le réglage de l'hôtel pour décider d'un appel ; <c>null</c> = jamais réglé, donc désactivé.</summary>
    public Task<VirtualReceptionist?> FindAsync(Guid hotelId, CancellationToken cancellationToken) =>
        db.VirtualReceptionists.AsNoTracking().SingleOrDefaultAsync(r => r.EstablishmentId == hotelId, cancellationToken);

    /// <summary>Enregistre le réglage (le crée au premier enregistrement).</summary>
    public async Task<VirtualReceptionist> SaveAsync(Guid hotelId, Guid employeeId, Settings settings, CancellationToken cancellationToken)
    {
        try
        {
            return await ConflictRetry.RunAsync(db, () => ApplyAsync(hotelId, employeeId, settings, cancellationToken));
        }
        catch (DbUpdateException error) when (IsFirstSaveRace(error))
        {
            // Deux premiers enregistrements au même instant : le second a
            // tenté de créer la ligne que le premier venait de créer. On le
            // rejoue en mise à jour : le dernier enregistré gagne, comme d'habitude.
            db.ChangeTracker.Clear();
            return await ConflictRetry.RunAsync(db, () => ApplyAsync(hotelId, employeeId, settings, cancellationToken));
        }
    }

    private async Task<VirtualReceptionist> ApplyAsync(Guid hotelId, Guid employeeId, Settings settings, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var receptionist = await db.VirtualReceptionists.SingleOrDefaultAsync(r => r.EstablishmentId == hotelId, cancellationToken);
        if (receptionist is null)
        {
            receptionist = VirtualReceptionist.DisabledFor(hotelId, now);
            db.VirtualReceptionists.Add(receptionist);
        }

        // Le domaine vérifie tout (plage, longueur des infos) avant d'écrire.
        receptionist.Configure(settings.Enabled, settings.Mode, settings.TeamOffFrom, settings.TeamOffUntil, settings.Notes, employeeId, now);
        await db.SaveChangesAsync(cancellationToken);
        return receptionist;
    }

    private static bool IsFirstSaveRace(DbUpdateException error) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && postgres.ConstraintName == "pk_virtual_receptionist";
}
