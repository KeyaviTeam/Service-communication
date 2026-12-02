using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Atoo.Communication.Api.Calls.Domain;

/// <summary>
/// Poste autorisé à recevoir des appels : tablette d'accueil, téléphone de
/// service… Il est enregistré par un responsable de l'hôtel.
/// </summary>
/// <remarks>
/// <para>
/// Pourquoi un poste en plus du jeton de l'employé ? Le jeton dit QUI est
/// l'employé, pas SUR QUEL APPAREIL il se trouve. Sans poste autorisé, un
/// employé pourrait prendre son service depuis son téléphone personnel, chez
/// lui, et faire sonner les appels des voyageurs n'importe où.
/// </para>
/// <para>
/// À l'enregistrement, le poste reçoit un secret affiché une seule fois. On
/// n'en garde que l'empreinte : une fuite de la base ne donne pas les secrets.
/// </para>
/// </remarks>
public sealed class CallDevice
{
    public const int MaxLabelLength = 60;

    /// <summary>32 octets aléatoires : impossible à deviner par essais successifs.</summary>
    private const int SecretBytes = 32;

    private CallDevice()
    {
        // Pour Entity Framework.
    }

    public Guid Id { get; private set; }
    public Guid EstablishmentId { get; private set; }
    public string Label { get; private set; } = string.Empty;

    /// <summary>Empreinte SHA-256 du secret ; le secret lui-même n'est jamais stocké.</summary>
    public byte[] SecretHash { get; private set; } = [];

    public Guid RegisteredBy { get; private set; }
    public DateTimeOffset RegisteredAt { get; private set; }
    public Guid? RevokedBy { get; private set; }
    public DateTimeOffset? RevokedAt { get; private set; }

    public bool IsRevoked => RevokedAt is not null;

    /// <summary>
    /// Enregistre un poste et renvoie son secret, à remettre une seule fois à
    /// l'appareil (qui le garde dans son stockage sécurisé).
    /// </summary>
    public static (CallDevice Device, string Secret) Register(Guid establishmentId, string label, Guid registeredBy, DateTimeOffset now)
    {
        var trimmed = label?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxLabelLength)
        {
            throw new RuleException(RuleCode.InvalidRequest,
                $"Le nom d'un poste doit faire de 1 à {MaxLabelLength} caractères.");
        }

        var secret = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(SecretBytes));
        var device = new CallDevice
        {
            Id = Guid.CreateVersion7(now),
            EstablishmentId = establishmentId,
            Label = trimmed,
            SecretHash = Hash(secret),
            RegisteredBy = registeredBy,
            RegisteredAt = now,
        };
        return (device, secret);
    }

    /// <summary>Le secret présenté est-il celui de ce poste, encore valide ?</summary>
    public bool Accepts(string? presentedSecret)
    {
        if (IsRevoked || string.IsNullOrEmpty(presentedSecret))
        {
            return false;
        }
        // Comparaison à temps constant : la durée de la comparaison ne doit
        // pas révéler combien de caractères étaient justes.
        return CryptographicOperations.FixedTimeEquals(Hash(presentedSecret), SecretHash);
    }

    public void Revoke(Guid revokedBy, DateTimeOffset now)
    {
        if (IsRevoked)
        {
            return;
        }
        RevokedBy = revokedBy;
        RevokedAt = now;
    }

    /// <summary>
    /// Un SHA-256 simple suffit ici, sans hachage lent à la bcrypt : le
    /// secret est tiré au hasard sur 256 bits, pas choisi par un humain. Il
    /// n'y a aucun dictionnaire à essayer.
    /// </summary>
    private static byte[] Hash(string secret) => SHA256.HashData(Encoding.UTF8.GetBytes(secret));
}
