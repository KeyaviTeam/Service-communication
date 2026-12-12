using System.Security.Cryptography;
using System.Text;

namespace Atoo.Communication.Api.Calls.Agent;

/// <summary>
/// Section de configuration <c>VirtualReceptionist</c> : l'agent vocal
/// LiveKit (« réceptionniste virtuel ») et les services où il lit la fiche
/// de l'hôtel.
/// </summary>
/// <remarks>
/// <para>
/// <b>Interrupteur général.</b> Tant que <see cref="Enabled"/> est faux, le
/// service se comporte exactement comme avant l'option, même pour un hôtel
/// qui l'a activée dans Business : rien ne part chez LiveKit.
/// </para>
/// <para>
/// <b>Secrets.</b> La clé du résumé n'est jamais en clair ici : seule son
/// empreinte SHA-256 est configurée. Le secret du compte de service vient de
/// l'environnement, jamais d'un fichier versionné.
/// </para>
/// </remarks>
public sealed class ReceptionistAgentOptions
{
    public const string SectionName = "VirtualReceptionist";

    /// <summary>Interrupteur général de l'option (faux par défaut).</summary>
    public bool Enabled { get; set; }

    /// <summary>Nom de l'agent dans LiveKit (Agent Builder › Advanced › Agent name).</summary>
    public string AgentName { get; set; } = "atoo-receptionniste";

    /// <summary>
    /// Empreinte SHA-256 (hexadécimal) de la clé que LiveKit envoie dans
    /// l'en-tête <c>X-Atoo-Agent-Key</c> avec le résumé de fin d'appel.
    /// </summary>
    public string SummaryKeySha256 { get; set; } = string.Empty;

    /// <summary>Adresse interne du service Hébergement (fiche publique de l'hôtel), par exemple <c>http://hebergement:8081</c>.</summary>
    public string HebergementUrl { get; set; } = string.Empty;

    /// <summary>Adresse interne du service Services du séjour (carte, demandes), par exemple <c>http://sejour:8080</c>.</summary>
    public string StayServicesUrl { get; set; } = string.Empty;

    /// <summary>Délai maximal d'un appel vers un autre service : un appel du voyageur ne doit pas attendre.</summary>
    public int OutboundTimeoutSeconds { get; set; } = 3;

    /// <summary>L'option peut servir : interrupteur ouvert et LiveKit sait où envoyer l'agent.</summary>
    public bool IsUsable => Enabled && !string.IsNullOrWhiteSpace(AgentName);

    /// <summary>
    /// La clé reçue est-elle la bonne ? Comparaison des empreintes en temps
    /// constant : la durée de la réponse n'aide pas à deviner la clé.
    /// </summary>
    public bool AcceptsSummaryKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || SummaryKeySha256.Length != 64)
        {
            return false;
        }
        byte[] expected;
        try
        {
            expected = Convert.FromHexString(SummaryKeySha256);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public static bool IsHttpUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
}

/// <summary>
/// Compte de service Keycloak de Communication (client <c>communication-service</c>,
/// client_credentials), pour lire la carte et créer les demandes dans Services du séjour.
/// </summary>
public sealed class ServiceAccountOptions
{
    public const string SectionName = "ServiceAccount";

    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public string TokenUrl { get; set; } = string.Empty;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ClientId) && !string.IsNullOrEmpty(ClientSecret) && ReceptionistAgentOptions.IsHttpUrl(TokenUrl);
}
