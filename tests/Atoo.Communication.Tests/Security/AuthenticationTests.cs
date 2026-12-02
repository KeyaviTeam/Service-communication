using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Atoo.Communication.Api.Diagnostics;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Security;

/// <summary>
/// Qui peut entrer, et surtout qui ne le peut pas.
/// Chaque test de refus correspond à une attaque ou à une erreur réelle.
/// </summary>
public sealed class AuthenticationTests(CommunicationApiFactory factory) : IClassFixture<CommunicationApiFactory>
{
    private const string SessionUrl = "/api/v1/communication/session";

    private async Task<HttpResponseMessage> GetSession(string? token)
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, SessionUrl);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await client.SendAsync(request);
    }

    // ------------------------------------------------------------ Accès permis

    [Fact]
    public async Task La_sonde_de_sante_repond_sans_jeton()
    {
        var response = await factory.CreateClient().GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Un_jeton_voyageur_emis_par_Spring_est_accepte()
    {
        var response = await GetSession(TestTokens.Client());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionEndpoints.SessionResponse>();
        Assert.Equal("CLIENT", session!.PrincipalType);
        Assert.Equal(TestTokens.ClientSubject, session.Subject);
        Assert.Null(session.EstablishmentId);
    }

    [Fact]
    public async Task Un_jeton_employe_porte_son_etablissement()
    {
        var response = await GetSession(TestTokens.Employee());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var session = await response.Content.ReadFromJsonAsync<SessionEndpoints.SessionResponse>();
        Assert.Equal("EMPLOYEE", session!.PrincipalType);
        Assert.Equal(TestTokens.HotelPublicId, session.EstablishmentId);
    }

    [Fact]
    public async Task Un_jeton_expire_depuis_quelques_secondes_passe_encore_comme_chez_Spring()
    {
        // Tolérance d'horloge de 30 s, identique à Spring : un jeton accepté
        // par l'un doit l'être par l'autre.
        var token = TestTokens.Sign(TestTokens.ClientClaims(expires: DateTimeOffset.UtcNow.AddSeconds(-10)));

        var response = await GetSession(token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ------------------------------------------------------------ Accès refusé

    [Fact]
    public async Task Sans_jeton_l_acces_est_refuse()
    {
        var response = await GetSession(token: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Un_jeton_expire_est_refuse()
    {
        var token = TestTokens.Sign(TestTokens.ClientClaims(expires: DateTimeOffset.UtcNow.AddMinutes(-2)));

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_signe_avec_un_autre_secret_est_refuse()
    {
        var token = TestTokens.Sign(TestTokens.ClientClaims(), secret: "un-autre-secret-tout-aussi-long-0123456789");

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_sans_signature_alg_none_est_refuse()
    {
        var token = TestTokens.WithoutSignature(TestTokens.ClientClaims());

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_modifie_apres_signature_est_refuse()
    {
        // Un voyageur réécrit son jeton pour se faire passer pour un employé,
        // en gardant la signature d'origine.
        var original = TestTokens.Client().Split('.');
        var forged = TestTokens.Sign(TestTokens.EmployeeClaims()).Split('.');
        var token = $"{original[0]}.{forged[1]}.{original[2]}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(token)).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_d_un_autre_emetteur_est_refuse()
    {
        var claims = TestTokens.ClientClaims();
        claims["iss"] = "un-autre-systeme";

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Sign(claims))).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_sans_date_d_expiration_est_refuse()
    {
        var claims = TestTokens.ClientClaims();
        claims.Remove("exp");

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Sign(claims))).StatusCode);
    }

    [Theory]
    [InlineData("REFRESH")]
    [InlineData("STAY_IDENTITY_DOCUMENT")]
    [InlineData("")]
    public async Task Seul_un_jeton_d_acces_ouvre_l_API(string tokenType)
    {
        // Un jeton de rafraîchissement dure 30 jours : s'il ouvrait l'API,
        // son vol vaudrait un accès d'un mois.
        var claims = TestTokens.ClientClaims();
        claims["tokenType"] = tokenType;

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Sign(claims))).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_sans_type_de_jeton_est_refuse()
    {
        var claims = TestTokens.ClientClaims();
        claims.Remove("tokenType");

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Sign(claims))).StatusCode);
    }

    [Theory]
    [InlineData("ADMIN")]
    [InlineData("client")]
    [InlineData("")]
    public async Task Un_type_de_porteur_inconnu_est_refuse(string principalType)
    {
        var claims = TestTokens.ClientClaims();
        claims["principalType"] = principalType;

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Sign(claims))).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_sans_sujet_est_refuse()
    {
        var claims = TestTokens.ClientClaims();
        claims.Remove("sub");

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetSession(TestTokens.Sign(claims))).StatusCode);
    }

    [Fact]
    public async Task Un_jeton_passe_dans_l_URL_est_ignore()
    {
        // Une URL finit dans les journaux des proxys et l'historique du
        // navigateur : un jeton ne doit jamais y voyager.
        var client = factory.CreateClient();

        var response = await client.GetAsync($"{SessionUrl}?access_token={TestTokens.Client()}");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Un_refus_n_explique_pas_pourquoi_le_jeton_est_invalide()
    {
        var token = TestTokens.Sign(TestTokens.ClientClaims(), secret: "un-autre-secret-tout-aussi-long-0123456789");

        var response = await GetSession(token);

        var challenge = Assert.Single(response.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Null(challenge.Parameter);
    }
}
