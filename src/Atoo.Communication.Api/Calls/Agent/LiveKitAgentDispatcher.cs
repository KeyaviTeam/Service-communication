using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Atoo.Communication.Api.Calls.Media;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Atoo.Communication.Api.Calls.Agent;

/// <summary>
/// Envoie l'agent vocal dans la salle d'un appel, et ferme la salle.
/// Interface pour une doublure dans les tests (aucun appel réel à LiveKit).
/// </summary>
public interface IAgentDispatcher
{
    /// <summary>Fait entrer l'agent <paramref name="agentName"/> dans la salle, avec la fiche en métadonnées.</summary>
    /// <exception cref="HttpRequestException">LiveKit injoignable ou qui refuse.</exception>
    Task DispatchAsync(string room, string agentName, string metadataJson, CancellationToken ct);

    /// <summary>Ferme la salle : l'agent la quitte, et sa facturation s'arrête. Sans erreur si elle n'existe plus.</summary>
    Task DeleteRoomAsync(string room, CancellationToken ct);
}

/// <summary>
/// API serveur de LiveKit (Twirp : un POST JSON par action), signée par un
/// jeton fabriqué avec le secret de l'API, comme pour les jetons d'entrée.
/// </summary>
/// <remarks>
/// Le jeton n'ouvre que la salle de l'appel concerné, pour une minute :
/// administrer cette salle et y envoyer un agent, rien d'autre.
/// </remarks>
public sealed class LiveKitAgentDispatcher(IHttpClientFactory httpClients, IOptions<LiveKitOptions> options, TimeProvider clock) : IAgentDispatcher
{
    public const string HttpClientName = "livekit-server";

    private static readonly JsonWebTokenHandler Handler = new();

    public async Task DispatchAsync(string room, string agentName, string metadataJson, CancellationToken ct)
    {
        // Champs du contrat Twirp de LiveKit (AgentDispatchService/CreateDispatch).
        using var response = await PostAsync("livekit.AgentDispatchService/CreateDispatch", room,
            new { agent_name = agentName, room, metadata = metadataJson }, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"LiveKit a refusé l'envoi de l'agent ({(int)response.StatusCode}).");
        }
    }

    public async Task DeleteRoomAsync(string room, CancellationToken ct)
    {
        using var response = await PostAsync("livekit.RoomService/DeleteRoom", room, new { room }, ct);
        // 404 : salle déjà fermée (le voyageur et l'agent sont partis). Pas une erreur.
        if (!response.IsSuccessStatusCode && response.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            throw new HttpRequestException($"LiveKit a refusé la fermeture de la salle ({(int)response.StatusCode}).");
        }
    }

    private async Task<HttpResponseMessage> PostAsync(string method, string room, object body, CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(ServerUrl(), $"twirp/{method}"))
        {
            Content = JsonContent.Create(body),
        };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AdminToken(room));
        return await httpClients.CreateClient(HttpClientName).SendAsync(message, ct);
    }

    /// <summary>wss://projet.livekit.cloud → https://projet.livekit.cloud/ (l'API serveur parle HTTP).</summary>
    private Uri ServerUrl()
    {
        var builder = new UriBuilder(options.Value.Url);
        builder.Scheme = builder.Scheme == "ws" ? "http" : "https";
        builder.Port = builder.Uri.IsDefaultPort ? -1 : builder.Port;
        builder.Path = "/";
        return builder.Uri;
    }

    private string AdminToken(string room)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        return Handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = settings.ApiKey,
            NotBefore = now.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            Expires = now.AddMinutes(1).UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = "atoo-communication",
                ["video"] = new Dictionary<string, object>
                {
                    ["room"] = room,
                    ["roomAdmin"] = true,
                    ["roomCreate"] = true,
                },
            },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.ApiSecret)),
                SecurityAlgorithms.HmacSha256),
        });
    }
}
