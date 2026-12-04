using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace Atoo.Communication.Tests.Support;

/// <summary>
/// Un employé de test : son jeton Keycloak, et les droits que le service doit
/// connaître pour lui (ils arrivent normalement par <c>staff.access.updated</c>).
/// </summary>
/// <param name="Hotel"><c>null</c> : l'appli n'envoie aucun hôtel.</param>
public sealed record TestStaff(string Token, Guid Subject, string? Hotel, string[] Permissions, bool IsOwner);

/// <summary>
/// Jetons de test au format Keycloak : contenu identique à ce que Keycloak
/// émet (typ, azp, realm_access, preferred_username…), signé en RS256 avec
/// une clé de test que le service reçoit comme clé publique du realm.
/// </summary>
/// <remarks>
/// Le contenu a été relevé sur de vrais jetons du Keycloak local
/// d'atoo-infra. Si Keycloak changeait de format, la vérification contre
/// atoo-infra (README, « Vérifier avec l'infra commune ») le dirait.
/// </remarks>
public static class TestTokens
{
    public const string BusinessIssuer = "https://keycloak.atoo.test/realms/business";
    public const string ClientIssuer = "https://keycloak.atoo.test/realms/client";

    /// <summary>Clé de signature des deux realms de test (Keycloak en a une par realm ; une seule suffit ici).</summary>
    /// <remarks>Ne sert qu'à signer : le service reçoit sa propre copie publique (<see cref="PublishedKey"/>).</remarks>
    public static readonly RsaSecurityKey SigningKey = NewKey("cle-de-test");

    /// <summary>
    /// Une copie PUBLIQUE et neuve de la clé du realm, comme celle que le
    /// service lirait chez Keycloak. Une instance RSA ne se partage pas entre
    /// fils d'exécution : les tests signent en parallèle pendant que
    /// plusieurs services vérifient, chacun a donc la sienne.
    /// </summary>
    public static RsaSecurityKey PublishedKey()
    {
        lock (SigningKey)
        {
            return new RsaSecurityKey(RSA.Create(SigningKey.Rsa.ExportParameters(includePrivateParameters: false))) { KeyId = SigningKey.KeyId };
        }
    }

    /// <summary>Une autre clé, que le service ne connaît pas.</summary>
    public static readonly RsaSecurityKey UnknownKey = NewKey("cle-inconnue");

    public const string ClientSubject = "4f9c2a1e-7b3d-4c8a-9e21-0a6b5d3c2f10";
    public const string EmployeeSubject = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

    /// <summary>Identifiant public de l'hôtel de test (en-tête <c>X-Establishment-Id</c>).</summary>
    public const string HotelPublicId = "0b7e4a52-3f1d-4c69-9a8e-6d2c1b0f5e34";

    /// <summary>Permissions d'un réceptionniste : décrocher, prendre son service (pas les messages).</summary>
    public static readonly string[] Receptionist = ["reservations.view", "calls.answer"];

    /// <summary>Contenu d'un jeton d'accès voyageur (realm client, appli mobile).</summary>
    public static Dictionary<string, object> GuestClaims(DateTimeOffset? expires = null, string? subject = null) =>
        Base(ClientIssuer, subject ?? ClientSubject, "atoo-mobile", ["client", "default-roles-client"], "client.test", expires);

    /// <summary>Contenu d'un jeton d'accès du personnel (realm business, Atoo Business).</summary>
    public static Dictionary<string, object> StaffClaims(string? subject = null, string application = "atoo-business", string role = "hotel-staff") =>
        Base(BusinessIssuer, subject ?? EmployeeSubject, application, [role, "default-roles-business"], "reception.test", expires: null);

    /// <summary>Contenu d'un jeton de compte de service (client_credentials).</summary>
    public static Dictionary<string, object> ServiceClaims(string client) =>
        Base(BusinessIssuer, Guid.NewGuid().ToString(), client, ["default-roles-business"], "service-account-" + client, expires: null);

    private static Dictionary<string, object> Base(
        string issuer, string subject, string application, string[] roles, string username, DateTimeOffset? expires)
    {
        var now = DateTimeOffset.UtcNow;
        return new Dictionary<string, object>
        {
            ["exp"] = (expires ?? now.AddMinutes(15)).ToUnixTimeSeconds(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["jti"] = Guid.NewGuid().ToString(),
            ["iss"] = issuer,
            ["sub"] = subject,
            ["typ"] = "Bearer",
            ["azp"] = application,
            ["realm_access"] = new Dictionary<string, object> { ["roles"] = roles },
            ["scope"] = "profile email",
            ["preferred_username"] = username,
        };
    }

    public static string Client(string? subject = null) => Sign(GuestClaims(subject: subject));

    /// <summary>
    /// Un employé de l'hôtel de test. Ses droits sont enregistrés par
    /// <c>CallsApi.ClientFor(TestStaff)</c>, comme s'ils étaient arrivés par message.
    /// </summary>
    public static TestStaff Employee(
        string? hotelPublicId = HotelPublicId, string[]? permissions = null, bool isOwner = false, string? subject = null)
    {
        var who = subject ?? EmployeeSubject;
        return new TestStaff(Sign(StaffClaims(who)), Guid.Parse(who), hotelPublicId, permissions ?? Receptionist, isOwner);
    }

    /// <summary>Jeton du compte de service d'un client Keycloak : aucun n'a sa place ici.</summary>
    public static string Service(string client) => Sign(ServiceClaims(client));

    /// <summary>Un agent ATOO connecté au back-office (rôle atoo-admin) : le support, et rien d'autre.</summary>
    public static string AtooAgent(string? subject = null) =>
        Sign(StaffClaims(subject ?? Guid.NewGuid().ToString(), application: "atoo-backoffice", role: "atoo-admin"));

    /// <summary>Signe un contenu en RS256, avec l'identifiant de clé dans l'en-tête, comme Keycloak.</summary>
    public static string Sign(Dictionary<string, object> claims, RsaSecurityKey? key = null)
    {
        var signingKey = key ?? SigningKey;
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["alg"] = "RS256",
            ["typ"] = "JWT",
            ["kid"] = signingKey.KeyId,
        }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        byte[] signature;
        lock (signingKey)
        {
            // Une signature à la fois par clé (voir PublishedKey).
            signature = signingKey.Rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{payload}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        return $"{header}.{payload}.{Base64Url(signature)}";
    }

    /// <summary>
    /// Attaque classique : signer en HMAC en prenant la clé PUBLIQUE du realm
    /// comme secret, en espérant que le serveur l'accepte.
    /// </summary>
    public static string SignWithPublicKeyAsHmacSecret(Dictionary<string, object> claims)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "HS256", ["kid"] = SigningKey.KeyId }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        byte[] secret;
        lock (SigningKey)
        {
            secret = SigningKey.Rsa.ExportSubjectPublicKeyInfo();
        }
        var signature = HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes($"{header}.{payload}"));
        return $"{header}.{payload}.{Base64Url(signature)}";
    }

    /// <summary>Jeton « non signé » (<c>alg: none</c>).</summary>
    public static string WithoutSignature(Dictionary<string, object> claims)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "none" }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        return $"{header}.{payload}.";
    }

    private static RsaSecurityKey NewKey(string id) => new(RSA.Create(2048)) { KeyId = id };

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
