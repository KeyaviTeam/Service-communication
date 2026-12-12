using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Api.Calls.Agent;

/// <summary>
/// Jeton du compte de service (client_credentials), gardé en mémoire jusqu'à
/// une minute avant son expiration. Même façon de faire que Services du
/// séjour vers Facturation. Le secret ne sort jamais dans les journaux.
/// </summary>
public sealed class ServiceAccountTokens(IHttpClientFactory httpClients, IOptions<ServiceAccountOptions> options, TimeProvider clock) : IDisposable
{
    public const string HttpClientName = "keycloak-service-account";

    private readonly SemaphoreSlim _lock = new(1, 1);
    private string? _token;
    private DateTimeOffset _expiresAt;

    public bool IsConfigured => options.Value.IsConfigured;

    public async Task<string> GetAsync(CancellationToken ct)
    {
        if (_token is not null && clock.GetUtcNow() < _expiresAt)
        {
            return _token;
        }

        await _lock.WaitAsync(ct);
        try
        {
            // Un autre appel a pu obtenir le jeton pendant qu'on attendait.
            if (_token is not null && clock.GetUtcNow() < _expiresAt)
            {
                return _token;
            }

            var account = options.Value;
            using var response = await httpClients.CreateClient(HttpClientName).PostAsync(account.TokenUrl, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = account.ClientId,
                ["client_secret"] = account.ClientSecret,
            }), ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Keycloak a refusé le jeton du compte de service ({(int)response.StatusCode}).");
            }

            var body = await response.Content.ReadFromJsonAsync<TokenResponse>(ct)
                ?? throw new HttpRequestException("Réponse de Keycloak illisible.");
            _token = body.AccessToken;
            _expiresAt = clock.GetUtcNow().AddSeconds(Math.Max(body.ExpiresIn - 60, 10));
            return _token;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Jeton refusé (expiré, secret changé) : on en redemandera un.</summary>
    public void Forget() => _token = null;

    public void Dispose() => _lock.Dispose();

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}
