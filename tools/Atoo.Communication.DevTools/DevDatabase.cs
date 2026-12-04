using Npgsql;

namespace Atoo.Communication.DevTools;

/// <summary>Droits de test dans la base commune locale.</summary>
internal static class DevDatabase
{
    /// <summary>
    /// Donne à l'employé de test ses droits dans l'hôtel de démonstration,
    /// comme le ferait le message <c>staff.access.updated</c> d'Hébergement.
    /// </summary>
    /// <remarks>
    /// Même écriture que le service (révision plus récente seulement). La
    /// révision est l'heure en millisecondes : la dernière commande gagne.
    /// </remarks>
    public static async Task<int> GrantAsync(DevPerson person, IReadOnlyDictionary<string, string> env, bool revoke)
    {
        var subject = await DevKeycloak.SubjectAsync(person, env);
        await using var connection = new NpgsqlConnection(DevInfra.AppConnection(env));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """
            INSERT INTO staff_access (establishment_id, subject, is_owner, permissions, revoked, revision, updated_at)
            VALUES ($1, $2, $3, $4, $5, $6, now())
            ON CONFLICT (establishment_id, subject) DO UPDATE
               SET is_owner = EXCLUDED.is_owner, permissions = EXCLUDED.permissions,
                   revoked = EXCLUDED.revoked, revision = EXCLUDED.revision, updated_at = EXCLUDED.updated_at
             WHERE staff_access.revision < EXCLUDED.revision
            """, connection);
        command.Parameters.AddWithValue(DevData.HotelId);
        command.Parameters.AddWithValue(subject);
        command.Parameters.AddWithValue(person.IsOwner);
        command.Parameters.AddWithValue(person.Permissions!);
        command.Parameters.AddWithValue(revoke);
        command.Parameters.AddWithValue(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync();

        Console.WriteLine(revoke
            ? $"{person.Username} n'a plus aucun droit dans l'hôtel {DevData.HotelId}."
            : $"{person.Username} : {(person.IsOwner ? "propriétaire" : string.Join(", ", person.Permissions!))} dans l'hôtel {DevData.HotelId}.");
        return 0;
    }
}
