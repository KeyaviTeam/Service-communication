using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration.UserSecrets;

namespace Atoo.Communication.DevTools;

/// <summary>
/// Les secrets de DÉVELOPPEMENT du service, dans son coffre de secrets
/// locaux (jamais dans un fichier du dépôt) : la connexion à la base commune
/// et le mot de passe RabbitMQ du compte « communication ».
/// </summary>
/// <remarks>Aucune valeur n'est jamais affichée ni passée sur une ligne de commande.</remarks>
internal static class DevSecrets
{
    public const string ConnectionKey = "ConnectionStrings:Communication";
    public const string RabbitPasswordKey = "RabbitMq:Password";

    /// <summary>
    /// Restes de l'ancienne identité (jetons Spring HS256) : effacés pour
    /// qu'aucun vieux secret ne traîne dans le coffre.
    /// </summary>
    private static readonly string[] Obsolete = ["Atoo:Jwt:Secret"];

    /// <summary>
    /// Tout est TOUJOURS réécrit d'après le .env : atoo-infra peut changer
    /// ses mots de passe de test.
    /// </summary>
    public static int Write(IReadOnlyDictionary<string, string> env)
    {
        var values = new Dictionary<string, string>
        {
            [ConnectionKey] = DevInfra.AppConnection(env),
            [RabbitPasswordKey] = DevInfra.Require(env, "RMQ_COMMUNICATION_PASSWORD"),
        };

        if (!Run(["set"], JsonSerializer.Serialize(values)))
        {
            Console.WriteLine("Échec de l'enregistrement des secrets (dotnet user-secrets).");
            return 1;
        }
        foreach (var key in Obsolete)
        {
            Run(["remove", key], input: null);
        }
        Console.WriteLine($"Secrets locaux à jour (valeurs non affichées) : {string.Join(", ", values.Keys)}.");
        return 0;
    }

    /// <summary>
    /// <c>dotnet user-secrets</c> ; pour « set », les valeurs passent en JSON
    /// sur l'entrée standard, jamais sur la ligne de commande.
    /// </summary>
    private static bool Run(string[] arguments, string? input)
    {
        var id = typeof(DevSecrets).Assembly.GetCustomAttribute<UserSecretsIdAttribute>()!.UserSecretsId;
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[] { "user-secrets", arguments[0], "--id", id }.Concat(arguments[1..]))
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start)!;
        if (input is not null)
        {
            process.StandardInput.Write(input);
        }
        process.StandardInput.Close();
        // Sorties lues mais jamais affichées : elles pourraient citer une valeur.
        process.StandardOutput.ReadToEnd();
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        return process.ExitCode == 0;
    }
}
