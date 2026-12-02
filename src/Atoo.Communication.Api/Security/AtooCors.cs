namespace Atoo.Communication.Api.Security;

/// <summary>
/// Origines web autorisées à appeler le service depuis un navigateur
/// (Atoo Business, back-office). L'application mobile n'est pas concernée :
/// le CORS est une règle des navigateurs uniquement.
/// </summary>
public static class AtooCors
{
    public const string SectionName = "Atoo:Cors:AllowedOrigins";

    public static IServiceCollection AddAtooCors(this IServiceCollection services, IConfiguration configuration)
    {
        // Liste explicite, jamais « * » : une origine absente de la
        // configuration est refusée. Liste vide = aucun navigateur autorisé.
        var origins = configuration.GetSection(SectionName).Get<string[]>() ?? [];

        services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
            .WithOrigins(origins)
            // L'authentification passe par l'en-tête Authorization, pas par
            // des cookies : inutile (et risqué) d'autoriser les credentials.
            // X-Requested-With et X-SignalR-User-Agent : envoyés par le client
            // SignalR. X-Atoo-Device-* : poste autorisé, à la prise de service.
            .WithHeaders("Authorization", "Content-Type", "X-Requested-With", "X-SignalR-User-Agent",
                "X-Atoo-Device-Id", "X-Atoo-Device-Secret")
            .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")));

        return services;
    }
}
