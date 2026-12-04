using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Atoo.Communication.DevTools;

/// <summary>
/// Demande de VRAIS jetons au Keycloak local d'atoo-infra, avec les comptes
/// de test de ses realms. Le service les vérifie exactement comme en
/// production : aucune clé de test, aucun raccourci.
/// </summary>
internal static class DevKeycloak
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Jeton d'accès de la personne ou du service désigné par le rôle.</summary>
    public static async Task<string> TokenAsync(DevPerson person, IReadOnlyDictionary<string, string> env)
    {
        var form = new Dictionary<string, string> { ["client_id"] = person.Client };
        if (person.Username is null)
        {
            // Compte de service : client_credentials avec le secret du client.
            form["grant_type"] = "client_credentials";
            form["client_secret"] = DevInfra.Require(env, person.SecretName!);
        }
        else
        {
            // Personne : mot de passe des comptes de test (KC_TEST_PASSWORD).
            form["grant_type"] = "password";
            form["username"] = person.Username;
            form["password"] = DevInfra.Require(env, "KC_TEST_PASSWORD");
        }

        using var response = await Http.PostAsync(
            $"{DevInfra.Keycloak}/realms/{person.Realm}/protocol/openid-connect/token", new FormUrlEncodedContent(form));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (!response.IsSuccessStatusCode || !body.TryGetProperty("access_token", out var token))
        {
            // L'erreur de Keycloak (« invalid_grant »…) ne contient aucun secret.
            var error = body.TryGetProperty("error", out var e) ? e.GetString() : response.StatusCode.ToString();
            throw new InvalidOperationException($"Keycloak refuse le jeton de {person.Role} : {error}. atoo-infra est-il lancé ?");
        }
        return token.GetString()!;
    }

    /// <summary>
    /// L'identifiant (sub) du compte. Keycloak le tire au hasard à chaque
    /// import du realm : on le relit dans un jeton plutôt que de le figer.
    /// </summary>
    public static async Task<Guid> SubjectAsync(DevPerson person, IReadOnlyDictionary<string, string> env)
    {
        // Lecture du contenu seulement : la signature, c'est le service qui la vérifie.
        var payload = (await TokenAsync(person, env)).Split('.')[1].Replace('-', '+').Replace('_', '/');
        var json = Encoding.UTF8.GetString(Convert.FromBase64String(payload.PadRight(payload.Length + ((4 - (payload.Length % 4)) % 4), '=')));
        return JsonDocument.Parse(json).RootElement.GetProperty("sub").GetGuid();
    }
}
