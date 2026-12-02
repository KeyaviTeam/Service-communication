using System.Text;
using System.Text.Json;
using Atoo.Communication.Api.Calls.Media;
using Atoo.Communication.Tests.Calls.Domain;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Atoo.Communication.Tests.Calls.Media;

/// <summary>
/// Le jeton LiveKit ouvre la voix d'UN appel, pour UNE personne, avec le
/// micro seulement, et pour peu de temps.
/// </summary>
public sealed class LiveKitTokenTests
{
    private const string ApiKey = "cle-livekit";
    private const string ApiSecret = "secret-livekit-de-test-uniquement-0123456789";

    private static readonly FakeTimeProvider Clock = new(Given.Now);

    private static LiveKitTokenIssuer Issuer() => new(
        Options.Create(new LiveKitOptions { Url = "wss://livekit.test", ApiKey = ApiKey, ApiSecret = ApiSecret }),
        Clock);

    /// <summary>Vérifie la signature comme LiveKit le fera, et renvoie le contenu.</summary>
    private static async Task<JsonWebToken> ValidatedAsync(string token)
    {
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = ApiKey,
            ValidateAudience = false,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiSecret)),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            LifetimeValidator = (_, _, _, _) => true,
        });
        Assert.True(result.IsValid, result.Exception?.Message);
        return (JsonWebToken)result.SecurityToken;
    }

    private static JsonElement Grant(JsonWebToken token) =>
        JsonDocument.Parse(Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(token.EncodedPayload))).RootElement.GetProperty("video");

    [Fact]
    public async Task Le_voyageur_entre_dans_la_salle_de_son_appel_et_nulle_part_ailleurs()
    {
        var call = Given.RingingCall();

        var access = Issuer().ForGuest(call);
        var token = await ValidatedAsync(access.Token);

        Assert.Equal(call.Id.ToString(), access.Room);
        Assert.Equal($"guest-{call.CallerId}", token.Subject);
        Assert.Equal(call.Id.ToString(), Grant(token).GetProperty("room").GetString());
        Assert.True(Grant(token).GetProperty("roomJoin").GetBoolean());
    }

    [Fact]
    public async Task Micro_seulement_ni_camera_ni_ecran_ni_donnees()
    {
        var token = await ValidatedAsync(Issuer().ForStaff(Given.RingingCall(), Given.Awa).Token);
        var grant = Grant(token);

        Assert.Equal(["microphone"], grant.GetProperty("canPublishSources").EnumerateArray().Select(s => s.GetString()));
        Assert.False(grant.GetProperty("canPublishData").GetBoolean());
        // Aucun droit d'administration de salle.
        Assert.False(grant.TryGetProperty("roomAdmin", out _));
        Assert.False(grant.TryGetProperty("roomCreate", out _));
    }

    [Fact]
    public async Task L_employe_apparait_comme_la_reception_pas_sous_son_nom()
    {
        var token = await ValidatedAsync(Issuer().ForStaff(Given.RingingCall(), Given.Awa).Token);

        Assert.Equal($"staff-{Given.Awa}", token.Subject);
        Assert.Equal("Réception", token.GetClaim("name").Value);
    }

    [Fact]
    public async Task Le_jeton_expire_vite()
    {
        var token = await ValidatedAsync(Issuer().ForGuest(Given.RingingCall()).Token);

        Assert.Equal(Given.Now.UtcDateTime, token.ValidFrom);
        Assert.Equal(Given.Now.AddMinutes(5).UtcDateTime, token.ValidTo);
    }

    [Fact]
    public async Task Un_jeton_signe_avec_un_autre_secret_est_refuse_par_LiveKit()
    {
        var forged = new LiveKitTokenIssuer(
            Options.Create(new LiveKitOptions { Url = "wss://x", ApiKey = ApiKey, ApiSecret = new string('x', 40) }), Clock)
            .ForGuest(Given.RingingCall()).Token;

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(forged, new TokenValidationParameters
        {
            ValidIssuer = ApiKey,
            ValidateAudience = false,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(ApiSecret)),
            LifetimeValidator = (_, _, _, _) => true,
        });

        Assert.False(result.IsValid);
    }
}
