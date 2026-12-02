using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;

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
        // Comme pour le secret JWT : sans base configurée, le service refuse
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
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention();
}

/// <summary>
/// Utilisé uniquement par l'outil <c>dotnet ef</c> pour générer les
/// migrations. Il n'ouvre aucune connexion : générer une migration compare
/// le modèle C# au dernier instantané, sans toucher à une base.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<CommunicationDbContext>
{
    public CommunicationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CommunicationDbContext>();
        DatabaseSetup.Configure(options, "Host=localhost;Database=atoo_communication_design");
        return new CommunicationDbContext(options.Options);
    }
}
