using System.Security.Claims;
using Atoo.Communication.Api.Security;

namespace Atoo.Communication.Api.Diagnostics;

/// <summary>
/// « Mon jeton est-il accepté par ce service, et pour qui me prend-il ? »
/// </summary>
/// <remarks>
/// Utile aux applications et aux autres services pour vérifier leur
/// intégration sans deviner. La réponse ne contient que ce que le jeton de
/// l'appelant dit déjà de lui-même : rien qu'il ne sache pas.
/// </remarks>
public static class SessionEndpoints
{
    public sealed record SessionResponse(string PrincipalType, string Subject, string? EstablishmentId);

    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder routes)
    {
        // Pas de politique précise : la politique par défaut (jeton valide,
        // quel que soit le porteur) s'applique.
        routes.MapGet("/api/v1/communication/session", (ClaimsPrincipal user) => new SessionResponse(
            user.FindFirstValue(AtooClaims.PrincipalType)!,
            user.FindFirstValue(AtooClaims.Subject)!,
            user.FindFirstValue(AtooClaims.EstablishmentPublicId)));

        return routes;
    }
}
