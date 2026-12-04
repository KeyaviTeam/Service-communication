namespace Atoo.Communication.Api.Security;

/// <summary>
/// Noms des claims lus dans les jetons Keycloak, et de celui que CE service
/// ajoute après vérification.
/// </summary>
public static class AtooClaims
{
    /// <summary>Identifiant Keycloak de la personne (UUID).</summary>
    public const string Subject = "sub";

    /// <summary>Catégorie du jeton chez Keycloak : seul <see cref="AccessTokenType"/> ouvre l'API.</summary>
    public const string TokenType = "typ";

    /// <summary>Application qui a obtenu le jeton (<c>atoo-business</c>, <c>atoo-mobile</c>…).</summary>
    public const string AuthorizedParty = "azp";

    /// <summary>Rôles du realm, sous la forme <c>{"roles":["hotel-staff"]}</c>.</summary>
    public const string RealmAccess = "realm_access";

    /// <summary>
    /// Ajouté par ce service : la nature de l'appelant (<see cref="CallerKinds"/>).
    /// Un claim de même nom présent dans le jeton est retiré avant : seul le
    /// service décide de ce qu'il pose.
    /// </summary>
    public const string Kind = "atoo:kind";

    /// <summary>Seule valeur de <see cref="TokenType"/> acceptée : un jeton d'accès.</summary>
    public const string AccessTokenType = "Bearer";
}

/// <summary>
/// Les trois natures d'appelant. Trois périmètres disjoints, pas trois
/// niveaux : un agent ATOO n'a aucun droit hôtelier, un employé n'a aucun
/// droit sur un autre hôtel, un voyageur ne voit que ses séjours.
/// </summary>
/// <remarks>
/// Aucun autre service n'appelle celui-ci : un jeton de compte de service
/// est refusé.
/// </remarks>
public static class CallerKinds
{
    /// <summary>Voyageur, application mobile (realm <c>client</c>, rôle <c>client</c>).</summary>
    public const string Guest = "GUEST";

    /// <summary>Personnel d'un hôtel, Atoo Business (realm <c>business</c>, rôle <c>hotel-staff</c>).</summary>
    public const string Staff = "STAFF";

    /// <summary>
    /// Agent ATOO, back-office (realm <c>business</c>, application
    /// <c>atoo-backoffice</c>, rôle <c>atoo-admin</c>). Admis sur les routes
    /// du support SEULEMENT.
    /// </summary>
    public const string Agent = "AGENT";
}

/// <summary>Rôles Keycloak attendus (atoo-infra, <c>keycloak/realms</c>).</summary>
public static class KeycloakRoles
{
    public const string Guest = "client";
    public const string HotelStaff = "hotel-staff";
    public const string AtooAdmin = "atoo-admin";
}

/// <summary>Noms des politiques d'autorisation, à poser sur chaque groupe de routes.</summary>
public static class AtooPolicies
{
    /// <summary>Voyageur (application mobile).</summary>
    public const string Client = "atoo-client";

    /// <summary>Employé qui peut prendre son service et décrocher, dans l'hôtel choisi.</summary>
    public const string CallsAnswer = "atoo-calls-answer";

    /// <summary>Employé qui peut configurer lignes et postes autorisés, dans l'hôtel choisi.</summary>
    public const string CallsManage = "atoo-calls-manage";

    /// <summary>Employé qui répond aux messages des voyageurs et écrit au support, dans l'hôtel choisi.</summary>
    public const string MessagesReply = "atoo-messages-reply";

    /// <summary>Agent ATOO du support (conversations avec voyageurs et hôtels).</summary>
    public const string SupportConversations = "atoo-support-conversations";

    /// <summary>
    /// Canal temps réel : un voyageur, un agent, ou un employé qui décroche
    /// ou répond aux messages dans l'hôtel choisi.
    /// </summary>
    public const string Realtime = "atoo-realtime";
}

/// <summary>
/// Permissions du personnel utilisées par ce service. Elles arrivent par le
/// message <c>staff.access.updated</c>, pas dans le jeton.
/// </summary>
public static class AtooPermissions
{
    public const string CallsAnswer = "calls.answer";
    public const string CallsManage = "calls.manage";
    public const string MessagesReply = "messages.reply";
}
