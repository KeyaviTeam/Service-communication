using Atoo.Communication.Api.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

namespace Atoo.Communication.Api.Security;

/// <summary>Exigence : un employé avec l'une de ces permissions sur l'hôtel qu'il désigne.</summary>
/// <param name="AnyOf">Une seule suffit (le canal temps réel en accepte deux).</param>
/// <param name="StaffOnly">
/// Faux : les autres natures d'appelant admises par la politique (voyageur,
/// agent) passent sans contrôle d'hôtel.
/// </param>
public sealed record StaffPermissionRequirement(string[] AnyOf, bool StaffOnly = true) : IAuthorizationRequirement;

/// <summary>Où l'employé désigne l'hôtel au nom duquel il agit.</summary>
public static class StaffHeaders
{
    /// <summary>En-tête des requêtes HTTP.</summary>
    public const string Establishment = "X-Establishment-Id";

    /// <summary>
    /// Paramètre d'URL, accepté SEULEMENT sur le canal temps réel : un
    /// navigateur ne peut pas ajouter d'en-tête à une connexion WebSocket.
    /// Ce n'est pas un secret (l'identifiant public de l'hôtel) ; il est
    /// vérifié exactement comme l'en-tête.
    /// </summary>
    public const string EstablishmentQuery = "establishmentId";
}

/// <summary>
/// Vérifie qu'un employé a la permission demandée sur l'hôtel au nom duquel
/// il agit, d'après la copie locale des droits (<c>staff_access</c>).
/// </summary>
/// <remarks>
/// <para>
/// L'hôtel vient de l'en-tête <c>X-Establishment-Id</c>, choisi par l'appli :
/// il n'est donc cru qu'APRÈS cette vérification. Un employé qui met l'hôtel
/// d'un concurrent dans l'en-tête n'a aucune ligne de droits pour lui, et
/// il est refusé.
/// </para>
/// <para>
/// <b>Fermé par défaut.</b> Pas de ligne (message de droits pas encore
/// reçu), ligne retirée, permission absente : refus.
/// </para>
/// </remarks>
public sealed class StaffPermissionHandler(CommunicationDbContext db, IHttpContextAccessor accessor)
    : AuthorizationHandler<StaffPermissionRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, StaffPermissionRequirement requirement)
    {
        var kind = CallerIdentity.Kind(context.User);
        if (!requirement.StaffOnly && kind is CallerKinds.Guest or CallerKinds.Agent)
        {
            context.Succeed(requirement);
            return;
        }

        var http = accessor.HttpContext;
        if (http is null || kind != CallerKinds.Staff || CallerIdentity.SubjectId(context.User) is not { } subject)
        {
            return;
        }

        if (RequestedHotel(http) is not { } hotelId)
        {
            Refuse(context, http, CommonCodes.EstablishmentRequired);
            return;
        }

        var access = await db.StaffAccess.AsNoTracking()
            .SingleOrDefaultAsync(a => a.EstablishmentId == hotelId && a.Subject == subject, http.RequestAborted);

        // Deux refus distincts pour l'appli : « pas cet hôtel » (aucun droit, ou
        // droits retirés) et « pas cette action ». L'employé n'apprend rien
        // qu'il ne sache déjà : ce sont ses propres droits.
        if (access is null || !requirement.AnyOf.Any(access.Allows))
        {
            Refuse(context, http, access is null || access.Revoked
                ? CommonCodes.EstablishmentAccessDenied
                : CommonCodes.InsufficientPermission);
            return;
        }

        CallerIdentity.SetVerifiedStaff(http, access);
        context.Succeed(requirement);
    }

    /// <summary>
    /// L'hôtel désigné : l'en-tête, ou sur le canal temps réel seulement, le
    /// paramètre d'URL. Une seule valeur, un UUID non nul ; sinon <c>null</c>.
    /// </summary>
    private static Guid? RequestedHotel(HttpContext http)
    {
        var values = http.Request.Headers[StaffHeaders.Establishment];
        if (values.Count == 0 && http.Request.Path.StartsWithSegments(KeycloakAuthentication.RealtimePath))
        {
            values = http.Request.Query[StaffHeaders.EstablishmentQuery];
        }
        return values.Count == 1 && Guid.TryParse(values[0], out var hotelId) && hotelId != Guid.Empty ? hotelId : null;
    }

    private void Refuse(AuthorizationHandlerContext context, HttpContext http, string code)
    {
        ApiErrors.SetRefusal(http, code);
        context.Fail(new AuthorizationFailureReason(this, code));
    }
}
