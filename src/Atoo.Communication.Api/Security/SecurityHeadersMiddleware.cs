namespace Atoo.Communication.Api.Security;

/// <summary>
/// Ajoute à chaque réponse les en-têtes de protection d'une API JSON.
/// </summary>
/// <remarks>
/// Ce service ne sert jamais de page web : les en-têtes interdisent donc tout
/// ce qu'un navigateur pourrait faire de ses réponses (les interpréter comme
/// du HTML, les afficher dans un cadre, les garder en cache).
/// </remarks>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;

        // Le navigateur ne doit pas « deviner » un autre type que celui annoncé.
        headers.XContentTypeOptions = "nosniff";

        // Interdit l'affichage dans un cadre (protection contre le clickjacking).
        headers.XFrameOptions = "DENY";

        // Aucune ressource ne doit être chargée depuis une réponse de l'API.
        headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";

        // L'adresse de l'API (et ses identifiants) ne fuit pas vers d'autres sites.
        headers["Referrer-Policy"] = "no-referrer";

        // Les réponses contiennent des données personnelles (appels, messages) :
        // ni le navigateur ni un proxy intermédiaire ne doivent les garder.
        headers.CacheControl = "no-store";

        return next(context);
    }
}
