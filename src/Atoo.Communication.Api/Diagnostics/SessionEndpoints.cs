using System.Security.Claims;
using Atoo.Communication.Api.Security;

namespace Atoo.Communication.Api.Diagnostics;

/// <summary>
/// « Mon jeton est-il accepté par ce service, et pour qui me prend-il ? »
/// </summary>
/// <remarks>
/// Utile aux applications pour vérifier leur intégration sans deviner. La
/// réponse ne contient que ce que le jeton de l'appelant dit déjà de
/// lui-même : rien qu'il ne sache pas. Les droits d'un employé dépendent de
/// l'hôtel choisi : ils ne sont pas ici.
/// </remarks>
public static class SessionEndpoints
{
    /// <param name="Kind"><c>GUEST</c> (voyageur), <c>STAFF</c> (personnel d'un hôtel) ou <c>AGENT</c> (support ATOO).</param>
    /// <param name="Subject">Identifiant Keycloak (<c>sub</c>).</param>
    public sealed record SessionResponse(string Kind, string Subject);

    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder routes)
    {
        // Pas de politique précise : la politique par défaut (jeton valide,
        // quel que soit le porteur) s'applique.
        routes.MapGet("/api/v1/communication/session", (ClaimsPrincipal user) => new SessionResponse(
            CallerIdentity.Kind(user)!,
            CallerIdentity.RequireSubjectId(user).ToString()));

        return routes;
    }
}
