using System.Text;

namespace Atoo.Communication.Api.Security;

/// <summary>
/// Réglages de vérification des jetons émis par le backend Spring.
/// Section de configuration : <c>Atoo:Jwt</c> (variable d'environnement
/// <c>Atoo__Jwt__Secret</c>, par exemple).
/// </summary>
public sealed class AtooJwtOptions
{
    public const string SectionName = "Atoo:Jwt";

    /// <summary>
    /// Taille minimale de la clé HS256 : 256 bits, soit 32 octets. C'est aussi
    /// le minimum imposé par la bibliothèque JWT de Spring, donc un secret
    /// valide là-bas l'est ici.
    /// </summary>
    public const int MinimumSecretBytes = 32;

    /// <summary>
    /// Secret partagé avec Spring. Jamais dans un fichier versionné : il vient
    /// des variables d'environnement en production, et des « user secrets »
    /// en local.
    /// </summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>Émetteur attendu, identique à <c>atoo.security.jwt.issuer</c> côté Spring.</summary>
    public string Issuer { get; set; } = "atoo-backend";

    /// <summary>
    /// Exiger le second facteur pour les agents ATOO, comme
    /// <c>atoo.security.backoffice-mfa-required</c> côté Spring. Les deux
    /// valeurs doivent rester alignées.
    /// </summary>
    public bool BackofficeMfaRequired { get; set; }

    /// <summary>
    /// La clé est comptée en octets UTF-8, exactement comme Spring la
    /// construit (<c>secret.getBytes(UTF_8)</c>) : un même secret donne donc
    /// la même clé des deux côtés.
    /// </summary>
    public byte[] SigningKeyBytes() => Encoding.UTF8.GetBytes(Secret);

    public bool HasStrongSecret() =>
        !string.IsNullOrWhiteSpace(Secret) && SigningKeyBytes().Length >= MinimumSecretBytes;
}
