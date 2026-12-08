using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Atoo.Communication.Api.Persistence;

/// <summary>
/// Chaîne de connexion. Section <c>ConnectionStrings</c>, clé
/// <c>Communication</c> (variable d'environnement
/// <c>ConnectionStrings__Communication</c>).
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "ConnectionStrings";

    public string Communication { get; set; } = string.Empty;
}

public static class DatabaseSetup
{
    public static IServiceCollection AddCommunicationDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        // Sans base configurée, le service refuse
        // de démarrer au lieu d'échouer au premier appel d'un voyageur.
        services.AddOptions<DatabaseOptions>()
            .Bind(configuration.GetSection(DatabaseOptions.SectionName))
            .Validate(o => !string.IsNullOrWhiteSpace(o.Communication),
                $"{DatabaseOptions.SectionName}:Communication est absent.")
            .ValidateOnStart();

        services.AddDbContext<CommunicationDbContext>((provider, options) =>
            Configure(options, provider.GetRequiredService<IOptions<DatabaseOptions>>().Value.Communication));

        return services;
    }

    /// <summary>Réglages communs au service et à l'outil de migration.</summary>
    internal static void Configure(DbContextOptionsBuilder options, string connectionString) =>
        options
            .UseNpgsql(WithoutKerberos(connectionString))
            .UseSnakeCaseNamingConvention();

    /// <summary>
    /// La base s'ouvre par mot de passe. Sans ce réglage, Npgsql essaie
    /// d'abord Kerberos et écrit une erreur au démarrage (bibliothèque
    /// libgssapi absente de l'image).
    /// </summary>
    internal static string WithoutKerberos(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString)
        {
            GssEncryptionMode = GssEncryptionMode.Disable,
        }.ConnectionString;
}

/// <summary>
/// Utilisé uniquement par l'outil <c>dotnet ef</c>. Générer une migration
/// n'ouvre aucune connexion : on compare le modèle C# au dernier instantané.
/// Pour APPLIQUER les migrations, la connexion (compte communication_flyway,
/// propriétaire des tables) vient de la variable
/// <c>ConnectionStrings__Communication</c> ; jamais d'un fichier.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CommunicationDbContext>
{
    public CommunicationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CommunicationDbContext>();
        DatabaseSetup.Configure(options,
            Environment.GetEnvironmentVariable("ConnectionStrings__Communication") ?? "Host=localhost;Database=communication_design");
        return new CommunicationDbContext(options.Options);
    }
}
