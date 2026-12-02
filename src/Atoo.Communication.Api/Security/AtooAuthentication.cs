using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Atoo.Communication.Api.Security;

/// <summary>
/// Branche la vérification des jetons du backend Spring et les politiques
/// d'accès du service.
/// </summary>
/// <remarks>
/// <para>
/// Ce service n'émet aucun jeton : il vérifie ceux que Spring délivre à la
/// connexion. Les règles reproduisent exactement celles de
/// <c>JwtService.parseAny</c> côté Spring (algorithme, émetteur, tolérance
/// d'horloge, type de jeton) pour qu'un jeton accepté ici le soit là-bas, et
/// inversement.
/// </para>
/// <para>
/// <b>Fermé par défaut.</b> Tout endpoint exige un jeton valide, sauf ceux qui
/// déclarent explicitement <c>AllowAnonymous</c> (la sonde de santé). Un
/// endpoint ajouté sans y penser est donc protégé, pas exposé.
/// </para>
/// </remarks>
public static class AtooAuthentication
{
    /// <summary>Tolérance d'horloge entre serveurs, identique à Spring (30 s).</summary>
    public static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    /// <summary>Seul chemin où un jeton est accepté dans l'URL (connexion temps réel).</summary>
    public const string RealtimePath = "/hubs/communication";

    public static IServiceCollection AddAtooAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        // Un secret absent ou trop court empêche le démarrage : mieux vaut un
        // service qui refuse de démarrer qu'un service qui accepte des jetons
        // signés avec une clé devinable.
        services.AddOptions<AtooJwtOptions>()
            .Bind(configuration.GetSection(AtooJwtOptions.SectionName))
            .Validate(o => o.HasStrongSecret(),
                $"{AtooJwtOptions.SectionName}:Secret est absent ou fait moins de {AtooJwtOptions.MinimumSecretBytes} octets.")
            .Validate(o => !string.IsNullOrWhiteSpace(o.Issuer), $"{AtooJwtOptions.SectionName}:Issuer est vide.")
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        // Les réglages sont lus au démarrage, une fois toute la configuration
        // chargée (fichiers, variables d'environnement, secrets), et pas au
        // moment où ce code s'exécute.
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<AtooJwtOptions>>((bearer, atooOptions) => ConfigureBearer(bearer, atooOptions.Value));

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build())
            .AddPolicy(AtooPolicies.Client, p => p.RequireClaim(AtooClaims.PrincipalType, PrincipalTypes.Client))
            // Un employé sans hôtel (compte tout juste inscrit) n'a aucun
            // hôtel au nom duquel parler : il est refusé.
            .AddPolicy(AtooPolicies.Employee, p => p.RequireAssertion(c => CallerIdentity.IsHotelEmployee(c.User)))
            .AddPolicy(AtooPolicies.CallsAnswer, p => p.RequireAssertion(c =>
                CallerIdentity.IsHotelEmployee(c.User) && CallerIdentity.HasPermission(c.User, AtooPermissions.CallsAnswer)))
            .AddPolicy(AtooPolicies.CallsManage, p => p.RequireAssertion(c =>
                CallerIdentity.IsHotelEmployee(c.User) && CallerIdentity.HasPermission(c.User, AtooPermissions.CallsManage)))
            .AddPolicy(AtooPolicies.Backoffice, p => p.RequireClaim(AtooClaims.PrincipalType, PrincipalTypes.Backoffice))
            .AddPolicy(AtooPolicies.MessagesReply, p => p.RequireAssertion(c =>
                CallerIdentity.IsHotelEmployee(c.User) && CallerIdentity.HasPermission(c.User, AtooPermissions.MessagesReply)))
            .AddPolicy(AtooPolicies.SupportConversations, p => p.RequireAssertion(c => CallerIdentity.IsSupportAgent(c.User)));

        return services;
    }

    private static void ConfigureBearer(JwtBearerOptions bearer, AtooJwtOptions atoo)
    {
        // Garder les noms de claims tels que Spring les écrit (« sub »,
        // « principalType »…). Sans ça, ASP.NET les renomme en URI longues
        // et le contrat entre services devient illisible.
        bearer.MapInboundClaims = false;

        // Ne jamais dire à l'appelant POURQUOI son jeton est refusé
        // (signature, expiration…) : c'est une aide pour un attaquant. Le
        // détail reste dans les journaux du serveur.
        bearer.IncludeErrorDetails = false;

        bearer.TokenValidationParameters = new TokenValidationParameters
        {
            IssuerSigningKey = new SymmetricSecurityKey(atoo.SigningKeyBytes()),
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,

            // Liste blanche d'algorithmes : un jeton « alg: none », ou signé
            // avec un autre algorithme que celui de Spring, est rejeté.
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],

            ValidateIssuer = true,
            ValidIssuer = atoo.Issuer,

            // Spring n'écrit pas encore d'audience dans ses jetons : on ne
            // peut donc pas l'exiger. À activer dès que Spring en émettra une
            // (voir README, « Évolutions de sécurité »).
            ValidateAudience = false,

            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = ClockSkew,

            NameClaimType = AtooClaims.Subject,
        };

        // Garde le jeton du voyageur pour la durée de la requête : on le
        // transmet au service Réservation, qui vérifie lui-même que la
        // réservation appartient bien à ce voyageur.
        bearer.SaveToken = true;

        bearer.Events = new JwtBearerEvents
        {
            // Exception unique à « jamais de jeton dans l'URL » : une
            // connexion WebSocket ne peut pas porter d'en-tête Authorization
            // depuis un navigateur. SignalR passe donc le jeton dans
            // « access_token », et on ne l'accepte QUE sur le chemin du temps
            // réel. Les journaux du reverse proxy ne doivent pas enregistrer
            // les paramètres de ces URL (voir README, déploiement).
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(accessToken) && context.HttpContext.Request.Path.StartsWithSegments(RealtimePath))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated = context =>
            {
                var failure = FindContractViolation(context.Principal, atoo);
                if (failure is not null)
                {
                    context.Fail(failure);
                }
                return Task.CompletedTask;
            },
        };
    }

    /// <summary>
    /// Règles que la signature seule ne garantit pas : un jeton parfaitement
    /// signé par Spring peut quand même ne pas avoir sa place ici.
    /// </summary>
    /// <returns>La raison du refus, ou <c>null</c> si le jeton est acceptable.</returns>
    internal static string? FindContractViolation(ClaimsPrincipal? principal, AtooJwtOptions options)
    {
        if (principal is null)
        {
            return "Jeton sans identité.";
        }

        if (principal.FindFirstValue(AtooClaims.TokenType) != AtooClaims.AccessTokenType)
        {
            return "Seuls les jetons d'accès sont acceptés.";
        }

        var principalType = principal.FindFirstValue(AtooClaims.PrincipalType);
        if (!PrincipalTypes.IsKnown(principalType))
        {
            return "Type de porteur inconnu.";
        }

        // Spring met dans « sub » l'identifiant public du compte, un UUID.
        // Autre chose (un numéro de téléphone, un identifiant interne) serait
        // un jeton émis par erreur : on ne le devine pas, on le refuse.
        if (CallerIdentity.SubjectId(principal) is null)
        {
            return "Jeton sans sujet UUID.";
        }

        var mfaDone = string.Equals(principal.FindFirstValue(AtooClaims.Mfa), "true", StringComparison.OrdinalIgnoreCase);
        if (options.BackofficeMfaRequired && principalType == PrincipalTypes.Backoffice && !mfaDone)
        {
            return "Une connexion avec second facteur est requise.";
        }

        return null;
    }
}
