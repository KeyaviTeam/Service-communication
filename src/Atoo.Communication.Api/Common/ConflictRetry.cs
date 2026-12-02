using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Common;

/// <summary>
/// Deux requêtes ont modifié le même appel au même instant : la base a
/// refusé la seconde. On la rejoue sur l'état à jour, et c'est le domaine
/// qui tranche (par exemple « un collègue a déjà décroché »).
/// </summary>
internal static class ConflictRetry
{
    private const int MaxAttempts = 3;

    public static async Task<T> RunAsync<T>(CommunicationDbContext db, Func<Task<T>> attempt)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await attempt();
            }
            catch (DbUpdateConcurrencyException) when (tries < MaxAttempts)
            {
                // Oublier ce qui a été lu : la tentative suivante relit tout.
                db.ChangeTracker.Clear();
            }
        }
    }
}
