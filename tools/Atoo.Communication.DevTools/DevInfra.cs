using System.Diagnostics;

namespace Atoo.Communication.DevTools;

/// <summary>
/// L'infra commune locale (dépôt atoo-infra) : ses adresses, et les mots de
/// passe de TEST de son fichier <c>.env</c>.
/// </summary>
/// <remarks>
/// Le fichier est relu à chaque commande et ses valeurs ne sont jamais
/// affichées ni recopiées dans ce dépôt. Par défaut on le cherche à côté de
/// ce dépôt (<c>../atoo-infra/.env</c>) ; la variable <c>ATOO_INFRA_ENV</c>
/// donne un autre chemin.
/// </remarks>
internal static class DevInfra
{
    public const string Keycloak = "http://localhost:8180";
    public const string Database = "Host=localhost;Port=5433;Database=communication";

    /// <summary>Lit le .env d'atoo-infra ; <c>null</c> (et un message) s'il manque.</summary>
    public static IReadOnlyDictionary<string, string>? ReadEnv()
    {
        var path = Environment.GetEnvironmentVariable("ATOO_INFRA_ENV")
            ?? Path.Combine(FindRepositoryRoot(), "..", "atoo-infra", ".env");
        if (!File.Exists(path))
        {
            Console.WriteLine($"Fichier .env d'atoo-infra introuvable : {Path.GetFullPath(path)}");
            Console.WriteLine("Clonez atoo-infra à côté de ce dépôt, ou donnez son chemin dans ATOO_INFRA_ENV.");
            return null;
        }

        // Format KEY=VALUE ; les lignes vides et les commentaires sont ignorés.
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path))
        {
            var text = line.Trim();
            var equals = text.IndexOf('=', StringComparison.Ordinal);
            if (text.Length == 0 || text.StartsWith('#') || equals <= 0)
            {
                continue;
            }
            values[text[..equals].Trim()] = text[(equals + 1)..].Trim().Trim('"');
        }
        return values;
    }

    /// <summary>Une valeur obligatoire du .env ; le message ne contient que son NOM.</summary>
    public static string Require(IReadOnlyDictionary<string, string> env, string name) =>
        env.TryGetValue(name, out var value) && value.Length > 0
            ? value
            : throw new InvalidOperationException($"{name} manque dans le .env d'atoo-infra.");

    /// <summary>Connexion du service : communication_app, qui lit et écrit mais ne crée rien.</summary>
    public static string AppConnection(IReadOnlyDictionary<string, string> env) =>
        $"{Database};Username=communication_app;Password={Require(env, "PG_COMMUNICATION_APP_PASSWORD")}";

    /// <summary>Connexion des migrations : communication_flyway, propriétaire des tables.</summary>
    public static string MigrationConnection(IReadOnlyDictionary<string, string> env) =>
        $"{Database};Username=communication_flyway;Password={Require(env, "PG_COMMUNICATION_FLYWAY_PASSWORD")}";

    /// <summary>
    /// Applique les migrations avec communication_flyway, le seul compte qui peut
    /// créer des tables. La connexion passe au processus <c>dotnet ef</c> par
    /// une variable d'environnement, pas par sa ligne de commande (visible
    /// des autres programmes du poste).
    /// </summary>
    public static int Migrate(IReadOnlyDictionary<string, string> env)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = FindRepositoryRoot() };
        foreach (var argument in new[] { "ef", "database", "update", "--project", "src/Atoo.Communication.Api" })
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["ConnectionStrings__Communication"] = MigrationConnection(env);

        using var process = Process.Start(start)!;
        process.WaitForExit();
        return process.ExitCode;
    }

    /// <summary>
    /// Le dossier qui contient <c>Atoo.Communication.slnx</c> : cherché depuis
    /// l'outil compilé, puis depuis le dossier courant (sortie de compilation
    /// placée ailleurs, par exemple avec <c>--artifacts-path</c>).
    /// </summary>
    public static string FindRepositoryRoot() =>
        FindUp(AppContext.BaseDirectory) ?? FindUp(Environment.CurrentDirectory)
        ?? throw new InvalidOperationException("Racine du dépôt introuvable : lancez la commande depuis le dépôt.");

    private static string? FindUp(string start)
    {
        var directory = new DirectoryInfo(start);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Atoo.Communication.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName;
    }
}
