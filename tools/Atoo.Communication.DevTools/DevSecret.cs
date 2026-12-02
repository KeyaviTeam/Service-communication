using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace Atoo.Communication.DevTools;

/// <summary>
/// Le secret JWT de développement, lu dans les secrets locaux partagés avec
/// le service (jamais dans un fichier du dépôt).
/// </summary>
internal static class DevSecret
{
    public const string Key = "Atoo:Jwt:Secret";

    /// <summary>Même minimum que le service et que Spring : 32 octets.</summary>
    public const int MinimumBytes = 32;

    public static string? Read() =>
        new ConfigurationBuilder()
            .AddUserSecrets(typeof(DevSecret).Assembly)
            .AddEnvironmentVariables()
            .Build()[Key];

    public static bool IsUsable(string? secret) =>
        secret is not null && System.Text.Encoding.UTF8.GetByteCount(secret) >= MinimumBytes;

    /// <summary>
    /// Crée un secret PROVISOIRE au hasard, en attendant celui de Spring. Ne
    /// remplace jamais un secret déjà présent (ce serait peut-être le vrai).
    /// La valeur n'est jamais affichée.
    /// </summary>
    public static int CreateProvisional()
    {
        if (IsUsable(Read()))
        {
            Console.WriteLine($"Un secret JWT est déjà enregistré : rien n'est changé.");
            Console.WriteLine($"Pour le remplacer par celui de Spring : dotnet user-secrets set \"{Key}\" \"<valeur>\" --project src/Atoo.Communication.Api");
            return 0;
        }

        var value = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)); // 64 caractères
        var id = typeof(DevSecret).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()!.UserSecretsId;

        // Arguments passés un par un (pas de ligne de commande à interpréter),
        // et la sortie n'est pas affichée : elle pourrait contenir la valeur.
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "user-secrets", "set", Key, value, "--id", id })
        {
            start.ArgumentList.Add(argument);
        }
        using var process = Process.Start(start)!;
        process.WaitForExit();

        if (process.ExitCode != 0)
        {
            Console.WriteLine("Échec de l'enregistrement du secret (dotnet user-secrets).");
            return 1;
        }
        Console.WriteLine("Secret JWT provisoire enregistré dans les secrets locaux (valeur non affichée).");
        Console.WriteLine("Quand l'équipe Auth donnera le vrai secret de développement, remplacez-le avec dotnet user-secrets set.");
        return 0;
    }
}
