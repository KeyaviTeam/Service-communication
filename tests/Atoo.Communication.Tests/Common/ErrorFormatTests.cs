using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Atoo.Communication.Api.Common;
using Atoo.Communication.Tests.Support;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Atoo.Communication.Tests.Common;

/// <summary>
/// Le corps d'erreur commun (règle R6) et l'identifiant de trace (R7) : les
/// applications lisent le même format que celui de l'ancien backend, quelle
/// que soit la couche qui refuse.
/// </summary>
public sealed class ErrorFormatTests(CommunicationApiFactory factory) : IClassFixture<CommunicationApiFactory>
{
    private const string Session = "/api/v1/communication/session";
    private const string GuestMessages = "/api/v1/communication/client/conversations/00000000-0000-0000-0000-000000000001/messages";

    private HttpClient As(string? token)
    {
        var client = factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return client;
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    // ------------------------------------------------------------ Forme

    [Fact]
    public async Task Un_refus_porte_les_neuf_champs_communs()
    {
        var response = await As(TestTokens.Client()).GetAsync("/api/v1/communication/inexistant?x=1");
        var body = await Body(response);

        Assert.Equal(
            ["timestamp", "status", "code", "message", "path", "traceId", "reason", "remainingAttempts", "errors"],
            body.EnumerateObject().Select(p => p.Name));
        Assert.Equal(404, body.GetProperty("status").GetInt32());
        Assert.Equal("NOT_FOUND", body.GetProperty("code").GetString());
        // Le chemin, sans la chaîne de requête (elle pourrait contenir n'importe quoi).
        Assert.Equal("/api/v1/communication/inexistant", body.GetProperty("path").GetString());
        Assert.True(DateTimeOffset.TryParse(body.GetProperty("timestamp").GetString(), out _));
        Assert.Equal(JsonValueKind.Null, body.GetProperty("errors").ValueKind);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Une_regle_metier_refusee_garde_son_code_et_son_message()
    {
        var response = await As(TestTokens.Client()).GetAsync("/api/v1/communication/client/stays/RES%20%3C1%3E/calls");
        var body = await Body(response);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", body.GetProperty("code").GetString());
        Assert.Equal("Référence de réservation invalide.", body.GetProperty("message").GetString());
    }

    // ------------------------------------------------------------ Codes communs

    [Fact]
    public async Task Sans_jeton_le_code_est_TOKEN_INVALID_et_le_defi_Bearer_reste_muet()
    {
        var response = await As(null).GetAsync(Session);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("TOKEN_INVALID", await response.ProblemCodeAsync());
        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Null(challenge.Parameter);
    }

    [Fact]
    public async Task Un_jeton_expire_dit_TOKEN_EXPIRED_pour_que_l_appli_le_rafraichisse()
    {
        var token = TestTokens.Sign(TestTokens.GuestClaims(expires: DateTimeOffset.UtcNow.AddMinutes(-5)));

        Assert.Equal("TOKEN_EXPIRED", await (await As(token).GetAsync(Session)).ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_jeton_falsifie_ne_dit_pas_pourquoi_il_est_refuse()
    {
        var forged = TestTokens.Sign(TestTokens.GuestClaims(), TestTokens.UnknownKey);
        var response = await As(forged).GetAsync(Session);

        Assert.Equal("TOKEN_INVALID", await response.ProblemCodeAsync());
        Assert.Equal("Authentification requise.", (await Body(response)).GetProperty("message").GetString());
    }

    [Fact]
    public async Task Un_porteur_qui_n_a_rien_a_faire_ici_recoit_FORBIDDEN_ACTOR_TYPE()
    {
        // Un voyageur sur une route de l'hôtel.
        var response = await As(TestTokens.Client()).GetAsync("/api/v1/communication/hotel/calls");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("FORBIDDEN_ACTOR_TYPE", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_employe_sans_hotel_dans_l_en_tete_recoit_ESTABLISHMENT_REQUIRED()
    {
        // Refusé avant toute lecture de la base.
        var response = await As(TestTokens.Employee().Token).GetAsync("/api/v1/communication/hotel/calls");

        Assert.Equal("ESTABLISHMENT_REQUIRED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_mauvaise_methode_recoit_METHOD_NOT_ALLOWED()
    {
        var response = await As(TestTokens.Client()).PostAsync(Session, null);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
        Assert.Equal("METHOD_NOT_ALLOWED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_corps_JSON_illisible_recoit_INVALID_REQUEST_BODY()
    {
        using var content = new StringContent("{\"text\": ", Encoding.UTF8, "application/json");
        var response = await As(TestTokens.Client()).PostAsync(GuestMessages, content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST_BODY", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_corps_trop_gros_recoit_PAYLOAD_TOO_LARGE()
    {
        // Le serveur de test en mémoire n'applique pas la limite de Kestrel
        // (16 Ko, vérifiée dans HttpHardeningTests) : on donne directement au
        // gestionnaire l'exception que Kestrel lève alors.
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddLogging().BuildServiceProvider(),
            Response = { Body = new MemoryStream() },
        };
        http.Request.Path = GuestMessages;
        var handler = new ApiExceptionHandler(NullLogger<ApiExceptionHandler>.Instance);

        await handler.TryHandleAsync(http, new BadHttpRequestException("Request body too large.", 413), CancellationToken.None);

        http.Response.Body.Position = 0;
        var body = JsonDocument.Parse(http.Response.Body).RootElement;
        Assert.Equal(413, http.Response.StatusCode);
        Assert.Equal("PAYLOAD_TOO_LARGE", body.GetProperty("code").GetString());
        Assert.DoesNotContain("too large", body.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Une_panne_interne_ne_revele_rien_de_technique()
    {
        // La base de cette usine de test n'existe pas : lire les droits échoue.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/communication/hotel/calls");
        request.Headers.Add("X-Establishment-Id", TestTokens.HotelPublicId);
        var response = await As(TestTokens.Employee().Token).SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("INTERNAL_ERROR", await response.ProblemCodeAsync());
        Assert.DoesNotContain("Npgsql", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("base-non-utilisee", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" at ", text, StringComparison.Ordinal); // pas de trace de pile
    }

    // ------------------------------------------------------------ Trace

    [Fact]
    public async Task L_identifiant_de_trace_recu_est_renvoye_et_ecrit_dans_l_erreur()
    {
        var client = As(null);
        client.DefaultRequestHeaders.Add("X-Trace-Id", "essai-1");

        var response = await client.GetAsync(Session);

        Assert.Equal("essai-1", Assert.Single(response.Headers.GetValues("X-Trace-Id")));
        Assert.Equal("essai-1", (await Body(response)).GetProperty("traceId").GetString());
    }

    [Fact]
    public async Task Sans_identifiant_de_trace_le_service_en_cree_un_meme_quand_tout_va_bien()
    {
        var response = await As(null).GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(Guid.TryParse(Assert.Single(response.Headers.GetValues("X-Trace-Id")), out _));
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("<script>")]
    [InlineData("trace;DROP")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task Un_identifiant_de_trace_douteux_est_remplace_et_ne_finit_pas_dans_les_journaux(string received)
    {
        var client = As(null);
        client.DefaultRequestHeaders.TryAddWithoutValidation("X-Trace-Id", received);

        var response = await client.GetAsync(Session);

        var sent = Assert.Single(response.Headers.GetValues("X-Trace-Id"));
        Assert.NotEqual(received, sent);
        Assert.True(Guid.TryParse(sent, out _));
    }
}
