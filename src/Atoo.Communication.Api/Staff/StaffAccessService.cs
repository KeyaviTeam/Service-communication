using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Staff;

/// <summary>
/// Le contenu d'un message <c>staff.access.updated</c> : l'état COMPLET des
/// droits d'une personne sur un hôtel après un changement.
/// </summary>
public sealed record StaffAccessUpdate(
    Guid EstablishmentId,
    Guid Subject,
    bool Owner,
    IReadOnlyList<string> Permissions,
    bool Revoked,
    long Revision);

/// <summary>
/// Tient à jour la copie locale des droits du personnel.
/// </summary>
public sealed partial class StaffAccessService(CommunicationDbContext db, TimeProvider clock, ILogger<StaffAccessService> logger)
{
    /// <summary>Garde-fous sur un message : un état de droits n'a rien à faire de milliers d'entrées.</summary>
    public const int MaxPermissions = 200;
    public const int MaxPermissionLength = 100;

    /// <summary>
    /// Applique un état de droits s'il est plus récent que celui connu.
    /// </summary>
    /// <returns>Vrai si l'état a été enregistré ; faux s'il était déjà connu ou plus ancien.</returns>
    /// <remarks>
    /// Une seule instruction SQL, atomique : « insérer, ou remplacer
    /// seulement si la révision reçue est plus haute ». Deux messages traités
    /// en même temps ne peuvent donc pas faire gagner le plus ancien, ce
    /// qu'un « lire puis écrire » en deux temps ne garantirait pas.
    /// </remarks>
    public async Task<bool> ApplyAsync(StaffAccessUpdate update, CancellationToken ct)
    {
        Validate(update);

        // Tri et dédoublonnage : la même liste s'écrit toujours pareil.
        var permissions = update.Permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var now = clock.GetUtcNow();

        var written = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO staff_access (establishment_id, subject, is_owner, permissions, revoked, revision, updated_at)
            VALUES ({update.EstablishmentId}, {update.Subject}, {update.Owner}, {permissions}, {update.Revoked}, {update.Revision}, {now})
            ON CONFLICT (establishment_id, subject) DO UPDATE
               SET is_owner = EXCLUDED.is_owner,
                   permissions = EXCLUDED.permissions,
                   revoked = EXCLUDED.revoked,
                   revision = EXCLUDED.revision,
                   updated_at = EXCLUDED.updated_at
             WHERE staff_access.revision < EXCLUDED.revision
            """, ct);

        if (written == 0)
        {
            LogIgnored(logger, update.EstablishmentId, update.Subject, update.Revision);
        }
        return written > 0;
    }

    /// <summary>
    /// Un message incohérent est refusé net (il partira en file d'erreur)
    /// plutôt qu'enregistré à moitié.
    /// </summary>
    private static void Validate(StaffAccessUpdate update)
    {
        if (update.EstablishmentId == Guid.Empty || update.Subject == Guid.Empty)
        {
            throw new ArgumentException("Hôtel ou personne absent.", nameof(update));
        }
        if (update.Revision < 0)
        {
            throw new ArgumentException("Révision négative.", nameof(update));
        }
        if (update.Permissions.Count > MaxPermissions
            || update.Permissions.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > MaxPermissionLength))
        {
            throw new ArgumentException("Liste de permissions invalide.", nameof(update));
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Droits de {Subject} sur {EstablishmentId} : révision {Revision} ignorée, une plus récente (ou la même) est déjà connue.")]
    private static partial void LogIgnored(ILogger logger, Guid establishmentId, Guid subject, long revision);
}
