using System.Text;
using Atoo.Communication.Api.Calls.Domain;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Atoo.Communication.Api.Calls.Media;

/// <summary>Section de configuration <c>LiveKit</c>.</summary>
public sealed class LiveKitOptions
{
    public const string SectionName = "LiveKit";

    /// <summary>Adresse WebSocket du serveur LiveKit, donnée aux applications (wss://…).</summary>
    public string Url { get; set; } = string.Empty;

    public string ApiKey { get; set; } = string.Empty;

    /// <summary>Secret de l'API LiveKit. Jamais dans un fichier versionné.</summary>
    public string ApiSecret { get; set; } = string.Empty;

    /// <summary>
    /// Durée pendant laquelle le jeton permet d'ENTRER dans l'appel. Une
    /// fois connecté, LiveKit renouvelle lui-même la session : un jeton court
    /// suffit, et un jeton volé devient vite inutile.
    /// </summary>
    public int TokenLifetimeMinutes { get; set; } = 5;
}

/// <summary>Ce qu'une application reçoit pour rejoindre la voix d'un appel.</summary>
/// <param name="Url">Serveur LiveKit.</param>
/// <param name="Token">Jeton d'entrée, valable pour cet appel seulement.</param>
/// <param name="Room">Salle LiveKit : l'identifiant de l'appel.</param>
public sealed record MediaAccess(string Url, string Token, string Room);

/// <summary>
/// Délivre les jetons d'entrée dans la voix d'un appel.
/// </summary>
/// <remarks>
/// <para>
/// Un jeton LiveKit est un JWT signé avec le secret de l'API LiveKit. Il dit
/// QUI entre, dans QUELLE salle, et avec QUELS droits. On le fabrique ici en
/// quelques lignes plutôt que d'ajouter une bibliothèque.
/// </para>
/// <para>
/// Droits accordés : parler (micro uniquement) et écouter. Ni caméra, ni
/// partage d'écran, ni canal de données : rien qui ne serve à un appel vocal.
/// </para>
/// </remarks>
public sealed class LiveKitTokenIssuer(IOptions<LiveKitOptions> options, TimeProvider clock)
{
    private static readonly JsonWebTokenHandler Handler = new();

    /// <summary>Le voyageur rejoint l'appel qu'il vient de lancer.</summary>
    public MediaAccess ForGuest(GuestCall call) => Issue(call, $"guest-{call.CallerId}", call.CallerName);

    /// <summary>L'employé qui vient de décrocher rejoint l'appel.</summary>
    public MediaAccess ForStaff(GuestCall call, Guid employeeId) => Issue(call, $"staff-{employeeId}", "Réception");

    private MediaAccess Issue(GuestCall call, string identity, string displayName)
    {
        var settings = options.Value;
        var now = clock.GetUtcNow();
        var room = call.Id.ToString();

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = settings.ApiKey,
            NotBefore = now.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            Expires = now.AddMinutes(settings.TokenLifetimeMinutes).UtcDateTime,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = identity,
                ["name"] = displayName,
                ["video"] = new Dictionary<string, object>
                {
                    ["room"] = room,
                    ["roomJoin"] = true,
                    ["canPublish"] = true,
                    ["canSubscribe"] = true,
                    ["canPublishData"] = false,
                    ["canPublishSources"] = new[] { "microphone" },
                },
            },
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.ApiSecret)),
                SecurityAlgorithms.HmacSha256),
        };

        return new MediaAccess(settings.Url, Handler.CreateToken(descriptor), room);
    }
}
