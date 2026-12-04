namespace Atoo.Communication.Api.Security;

/// <summary>
/// Réglages de vérification des jetons Keycloak. Section de configuration
/// <c>Atoo:Keycloak</c> (variables d'environnement
/// <c>Atoo__Keycloak__BusinessIssuer</c>, etc.).
/// </summary>
/// <remarks>
/// Aucun secret ici : les jetons sont signés par Keycloak avec sa clé privée,
/// et ce service ne lit que les clés PUBLIQUES, publiées par Keycloak à
/// l'adresse du realm. Un vol de cette configuration ne permet de fabriquer
/// aucun jeton.
/// </remarks>
public sealed class KeycloakOptions
{
    public const string SectionName = "Atoo:Keycloak";

    /// <summary>
    /// Adresse du realm du personnel des hôtels
    /// (<c>http://localhost:8180/realms/business</c> en local). C'est aussi
    /// l'émetteur (<c>iss</c>) exact des jetons de ce realm.
    /// </summary>
    public string BusinessIssuer { get; set; } = string.Empty;

    /// <summary>Adresse du realm des voyageurs (<c>…/realms/client</c>).</summary>
    public string ClientIssuer { get; set; } = string.Empty;

    /// <summary>
    /// Exiger HTTPS pour lire les clés publiques de Keycloak. Vrai partout
    /// sauf en local, où Keycloak tourne en HTTP dans Docker.
    /// </summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>Applications (<c>azp</c>) dont un jeton du personnel des hôtels est accepté.</summary>
    public string[] StaffApplications { get; set; } = ["atoo-business"];

    /// <summary>Applications dont un jeton de voyageur est accepté.</summary>
    public string[] GuestApplications { get; set; } = ["atoo-mobile"];

    /// <summary>
    /// Applications dont un jeton d'agent ATOO (rôle <c>atoo-admin</c>) est
    /// accepté, pour les routes du support seulement. Le second facteur de
    /// ces comptes est exigé par Keycloak (atoo-infra), pas vérifié ici :
    /// le jeton ne le dit pas de façon fiable.
    /// </summary>
    public string[] AgentApplications { get; set; } = ["atoo-backoffice"];

    internal bool IsValid() =>
        IsRealmUrl(BusinessIssuer)
        && IsRealmUrl(ClientIssuer)
        && !string.Equals(BusinessIssuer, ClientIssuer, StringComparison.Ordinal)
        && StaffApplications.Length > 0
        && GuestApplications.Length > 0
        // Une même application ne peut pas ouvrir deux périmètres.
        && !StaffApplications.Intersect(AgentApplications, StringComparer.Ordinal).Any()
        && StaffApplications.Concat(GuestApplications).Concat(AgentApplications).All(name => !string.IsNullOrWhiteSpace(name));

    // En HTTP, les clés du realm pourraient être remplacées en chemin : seul
    // le développement local (RequireHttpsMetadata = false) l'accepte. Vérifié
    // ici pour que le service refuse de DÉMARRER, plutôt que d'échouer en 500
    // à la première requête.
    private bool IsRealmUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && (url.Scheme == "https" || (url.Scheme == "http" && !RequireHttpsMetadata))
        && url.AbsolutePath.Contains("/realms/", StringComparison.Ordinal)
        && !value.EndsWith('/');
}
