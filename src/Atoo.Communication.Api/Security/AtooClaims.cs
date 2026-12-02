namespace Atoo.Communication.Api.Security;

/// <summary>
/// Noms des claims écrits par le backend Spring dans ses jetons d'accès.
/// </summary>
/// <remarks>
/// Ces noms forment un contrat entre services : ils doivent rester identiques,
/// caractère pour caractère, à ceux de <c>JwtService.java</c> côté Spring.
/// Les renommer ici, ou là-bas, rejetterait silencieusement tous les jetons.
/// </remarks>
public static class AtooClaims
{
    /// <summary>Identifiant public stable du compte (UUID), jamais un numéro de téléphone.</summary>
    public const string Subject = "sub";

    /// <summary>Nature du porteur : voir <see cref="PrincipalTypes"/>.</summary>
    public const string PrincipalType = "principalType";

    /// <summary>Catégorie du jeton : seul <see cref="AccessTokenType"/> est accepté ici.</summary>
    public const string TokenType = "tokenType";

    public const string ClientId = "clientId";
    public const string EmployeeId = "employeeId";

    /// <summary>Identifiant interne (numérique) de l'hôtel dans la base Spring. Non utilisé ici.</summary>
    public const string EstablishmentId = "establishmentId";

    /// <summary>
    /// Identifiant public (UUID) de l'hôtel de l'employé. C'est lui que ce
    /// service utilise : entre services, on n'échange que des identifiants
    /// publics. Claim demandé au service Authentification (contrat, §6).
    /// </summary>
    public const string EstablishmentPublicId = "establishmentPublicId";

    public const string Permissions = "permissions";

    /// <summary>Le propriétaire de l'hôtel a toutes les permissions, comme côté Spring.</summary>
    public const string IsOwner = "isOwner";
    public const string BackofficeUserId = "backofficeUserId";

    /// <summary>Vrai quand un agent ATOO s'est connecté avec un second facteur.</summary>
    public const string Mfa = "mfa";

    /// <summary>
    /// Seule valeur de <see cref="TokenType"/> acceptée. Un jeton de
    /// rafraîchissement, ou un jeton à usage spécial (pièce d'identité d'un
    /// séjour), ne doit jamais ouvrir une API.
    /// </summary>
    public const string AccessTokenType = "ACCESS";
}

/// <summary>
/// Les trois natures de porteur. Ce sont trois périmètres disjoints, pas trois
/// niveaux d'un même système : un agent ATOO n'a aucun droit hôtelier, et un
/// hôtel n'a aucun droit sur un autre hôtel.
/// </summary>
public static class PrincipalTypes
{
    /// <summary>Voyageur, application mobile Atoo.</summary>
    public const string Client = "CLIENT";

    /// <summary>Employé d'un hôtel, application Atoo Business.</summary>
    public const string Employee = "EMPLOYEE";

    /// <summary>Équipe de la plateforme ATOO, back-office.</summary>
    public const string Backoffice = "BACKOFFICE";

    public static bool IsKnown(string? value) =>
        value is Client or Employee or Backoffice;
}

/// <summary>Noms des politiques d'autorisation, à poser sur chaque endpoint.</summary>
public static class AtooPolicies
{
    public const string Client = "atoo-client";

    /// <summary>Employé rattaché à un hôtel (identifiant public de l'hôtel dans le jeton).</summary>
    public const string Employee = "atoo-employee";

    public const string Backoffice = "atoo-backoffice";

    /// <summary>Employé qui peut prendre son service et décrocher.</summary>
    public const string CallsAnswer = "atoo-calls-answer";

    /// <summary>Employé qui peut configurer lignes et postes autorisés.</summary>
    public const string CallsManage = "atoo-calls-manage";

    /// <summary>Employé qui répond aux messages des voyageurs et écrit au support.</summary>
    public const string MessagesReply = "atoo-messages-reply";

    /// <summary>Agent ATOO du support (conversations avec voyageurs et hôtels).</summary>
    public const string SupportConversations = "atoo-support-conversations";
}

/// <summary>Permissions utilisées par ce service (attribuées par le service Authentification).</summary>
public static class AtooPermissions
{
    // Hôtel.
    public const string CallsAnswer = "calls.answer";
    public const string CallsManage = "calls.manage";
    public const string MessagesReply = "messages.reply";

    // Équipe ATOO (rôles SUPPORT et ADMIN).
    public const string SupportConversations = "support.conversations";
}
