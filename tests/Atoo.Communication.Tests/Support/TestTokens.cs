using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Atoo.Communication.Tests.Support;

/// <summary>
/// Fabrique de jetons pour les tests, construits À LA MAIN (en-tête, contenu,
/// signature HMAC) plutôt qu'avec une bibliothèque JWT.
/// </summary>
/// <remarks>
/// C'est volontaire : on reproduit octet pour octet ce qu'écrit la
/// bibliothèque de Spring (en-tête <c>{"alg":"HS256"}</c> seul, dates en
/// secondes, identifiants numériques). Si le service n'acceptait que les
/// jetons produits par la bibliothèque .NET, ces tests le révéleraient.
/// </remarks>
public static class TestTokens
{
    /// <summary>Secret de test, 32 octets ou plus comme en production.</summary>
    public const string Secret = "secret-de-test-uniquement-0123456789abcdef";

    public const string Issuer = "atoo-backend";

    public const string ClientSubject = "4f9c2a1e-7b3d-4c8a-9e21-0a6b5d3c2f10";
    public const string EmployeeSubject = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d";

    /// <summary>Identifiant public de l'hôtel de test (claim <c>establishmentPublicId</c>).</summary>
    public const string HotelPublicId = "0b7e4a52-3f1d-4c69-9a8e-6d2c1b0f5e34";

    /// <summary>Permissions d'un réceptionniste : décrocher, prendre son service.</summary>
    public static readonly string[] Receptionist = ["reservations.read", "calls.answer"];

    /// <summary>Contenu d'un jeton d'accès voyageur, tel que Spring l'émet.</summary>
    public static Dictionary<string, object> ClientClaims(DateTimeOffset? expires = null, string? subject = null) => new()
    {
        ["iss"] = Issuer,
        ["sub"] = subject ?? ClientSubject,
        ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        ["exp"] = (expires ?? DateTimeOffset.UtcNow.AddMinutes(15)).ToUnixTimeSeconds(),
        ["principalType"] = "CLIENT",
        ["tokenType"] = "ACCESS",
        ["clientId"] = 42L,
    };

    /// <summary>Contenu d'un jeton d'accès employé, tel que Spring l'émettra.</summary>
    /// <param name="hotelPublicId"><c>null</c> : employé sans hôtel (compte tout juste créé).</param>
    /// <param name="permissions">Par défaut : réceptionniste (<see cref="Receptionist"/>).</param>
    public static Dictionary<string, object> EmployeeClaims(
        string? hotelPublicId = HotelPublicId, string[]? permissions = null, bool isOwner = false, string? subject = null)
    {
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["sub"] = subject ?? EmployeeSubject,
            ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["exp"] = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds(),
            ["principalType"] = "EMPLOYEE",
            ["tokenType"] = "ACCESS",
            ["employeeId"] = 12L,
            ["permissions"] = permissions ?? Receptionist,
            ["isOwner"] = isOwner,
        };
        if (hotelPublicId is not null)
        {
            // Spring émet aussi l'identifiant interne ; ce service ne lit que le public.
            claims["establishmentId"] = 7L;
            claims["establishmentPublicId"] = hotelPublicId;
        }
        return claims;
    }

    public static string Client(string? subject = null) => Sign(ClientClaims(subject: subject));

    public static string Employee(
        string? hotelPublicId = HotelPublicId, string[]? permissions = null, bool isOwner = false, string? subject = null) =>
        Sign(EmployeeClaims(hotelPublicId, permissions, isOwner, subject));

    /// <summary>Jeton d'un agent ATOO, avec ses permissions (le support : <c>support.conversations</c>).</summary>
    public static string Backoffice(string[] permissions, string? subject = null) => Sign(new Dictionary<string, object>
    {
        ["iss"] = Issuer,
        ["sub"] = subject ?? Guid.NewGuid().ToString(),
        ["iat"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
        ["exp"] = DateTimeOffset.UtcNow.AddMinutes(15).ToUnixTimeSeconds(),
        ["principalType"] = "BACKOFFICE",
        ["tokenType"] = "ACCESS",
        ["backofficeUserId"] = 3L,
        ["permissions"] = permissions,
    });

    /// <summary>Signe un contenu en HS256 (ou un autre HMAC), comme le fait Spring.</summary>
    public static string Sign(Dictionary<string, object> claims, string secret = Secret, string alg = "HS256")
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = alg }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        var signingInput = Encoding.ASCII.GetBytes($"{header}.{payload}");
        var key = Encoding.UTF8.GetBytes(secret);

        byte[] signature = alg switch
        {
            "HS256" => HMACSHA256.HashData(key, signingInput),
            "HS384" => HMACSHA384.HashData(key, signingInput),
            "HS512" => HMACSHA512.HashData(key, signingInput),
            _ => throw new ArgumentException($"Algorithme non géré par les tests : {alg}", nameof(alg)),
        };

        return $"{header}.{payload}.{Base64Url(signature)}";
    }

    /// <summary>
    /// Jeton « non signé » (<c>alg: none</c>) : attaque classique où l'on
    /// espère que le serveur accepte un jeton sans signature.
    /// </summary>
    public static string WithoutSignature(Dictionary<string, object> claims)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "none" }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        return $"{header}.{payload}.";
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
