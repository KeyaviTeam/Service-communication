using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Atoo.Communication.DevTools;

/// <summary>
/// Fabrique et vérifie des jetons au format de Spring (HS256, mêmes claims),
/// signés avec le secret de DÉVELOPPEMENT lu dans les secrets locaux.
/// </summary>
internal static class DevTokens
{
    public const string Issuer = "atoo-backend";

    /// <summary>Une journée de travail : assez pour tester, assez court si un jeton traîne.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    public static string For(DevPerson person, string secret)
    {
        var now = DateTimeOffset.UtcNow;
        var claims = new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["sub"] = person.Id.ToString(),
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.Add(Lifetime).ToUnixTimeSeconds(),
            ["principalType"] = person.Kind,
            ["tokenType"] = "ACCESS",
        };

        // Les claims propres à chaque type de compte, comme Spring les émet.
        switch (person.Kind)
        {
            case "CLIENT":
                claims["clientId"] = 1001L;
                break;
            case "EMPLOYEE":
                claims["employeeId"] = 2001L;
                claims["establishmentId"] = 1L;
                claims["establishmentPublicId"] = DevData.HotelId.ToString();
                claims["permissions"] = person.Permissions;
                claims["isOwner"] = person.IsOwner;
                break;
            case "BACKOFFICE":
                claims["backofficeUserId"] = 3001L;
                claims["permissions"] = person.Permissions;
                break;
        }

        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["alg"] = "HS256" }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(claims));
        return $"{header}.{payload}.{Sign($"{header}.{payload}", secret)}";
    }

    /// <summary>
    /// Vérifie un jeton de voyageur, comme le ferait le vrai service
    /// Réservation : signature HS256, émetteur, expiration, jeton d'accès.
    /// </summary>
    /// <returns>Le sujet (compte du voyageur), ou <c>null</c> si le jeton est refusé.</returns>
    public static Guid? VerifyGuest(string? token, string secret)
    {
        var parts = token?.Split('.');
        if (parts is not { Length: 3 })
        {
            return null;
        }

        try
        {
            using var header = JsonDocument.Parse(FromBase64Url(parts[0]));
            if (header.RootElement.GetProperty("alg").GetString() != "HS256")
            {
                return null; // « alg: none » et consorts : refusés.
            }

            // Comparaison à temps constant : la durée ne révèle rien de la signature attendue.
            var expected = Encoding.ASCII.GetBytes(Sign($"{parts[0]}.{parts[1]}", secret));
            if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(parts[2])))
            {
                return null;
            }

            using var payload = JsonDocument.Parse(FromBase64Url(parts[1]));
            var claims = payload.RootElement;
            var valid = claims.GetProperty("iss").GetString() == Issuer
                && claims.GetProperty("tokenType").GetString() == "ACCESS"
                && claims.GetProperty("principalType").GetString() == "CLIENT"
                && claims.GetProperty("exp").GetInt64() > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return valid && Guid.TryParse(claims.GetProperty("sub").GetString(), out var subject) ? subject : null;
        }
        catch (Exception error) when (error is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return null; // Jeton mal formé : refusé, sans détail.
        }
    }

    private static string Sign(string signingInput, string secret) =>
        Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.ASCII.GetBytes(signingInput)));

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '='));
    }
}
