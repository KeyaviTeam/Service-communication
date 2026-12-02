using System.Security.Claims;

namespace Atoo.Communication.Api.Security;

/// <summary>
/// Lecture de l'identité de l'appelant dans son jeton, en un seul endroit.
/// </summary>
/// <remarks>
/// Les endpoints n'appellent ces méthodes qu'APRÈS la politique d'accès, qui
/// a déjà vérifié la présence et le format des claims : les versions
/// « Require… » ne lèvent donc jamais en temps normal. Si elles levaient,
/// c'est qu'un endpoint a oublié sa politique, et mieux vaut une erreur
/// franche qu'un identifiant vide qui passerait inaperçu.
/// </remarks>
public static class CallerIdentity
{
    /// <summary>Identifiant public du compte (<c>sub</c>), ou <c>null</c> s'il n'est pas un UUID.</summary>
    public static Guid? SubjectId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AtooClaims.Subject), out var id) ? id : null;

    /// <summary>Identifiant public de l'hôtel d'un employé, ou <c>null</c>.</summary>
    public static Guid? HotelId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AtooClaims.EstablishmentPublicId), out var id) ? id : null;

    public static Guid RequireSubjectId(ClaimsPrincipal user) =>
        SubjectId(user) ?? throw new InvalidOperationException("Jeton sans sujet UUID : la politique d'accès n'a pas été appliquée.");

    public static Guid RequireHotelId(ClaimsPrincipal user) =>
        HotelId(user) ?? throw new InvalidOperationException("Jeton sans hôtel : la politique d'accès n'a pas été appliquée.");

    /// <summary>
    /// L'employé a-t-il cette permission ? Le propriétaire de l'hôtel les a
    /// toutes, exactement comme <c>EmployeePrincipal.can()</c> côté Spring.
    /// </summary>
    public static bool HasPermission(ClaimsPrincipal user, string permission)
    {
        var isOwner = string.Equals(user.FindFirstValue(AtooClaims.IsOwner), "true", StringComparison.OrdinalIgnoreCase);
        return isOwner || user.HasClaim(AtooClaims.Permissions, permission);
    }

    /// <summary>
    /// Agent ATOO du support. Pas de « propriétaire » côté ATOO : seule la
    /// permission compte.
    /// </summary>
    public static bool IsSupportAgent(ClaimsPrincipal user) =>
        user.HasClaim(AtooClaims.PrincipalType, PrincipalTypes.Backoffice)
        && SubjectId(user) is not null
        && user.HasClaim(AtooClaims.Permissions, AtooPermissions.SupportConversations);

    /// <summary>Employé rattaché à un hôtel désigné par son identifiant public.</summary>
    public static bool IsHotelEmployee(ClaimsPrincipal user) =>
        user.HasClaim(AtooClaims.PrincipalType, PrincipalTypes.Employee) && HotelId(user) is not null;
}
