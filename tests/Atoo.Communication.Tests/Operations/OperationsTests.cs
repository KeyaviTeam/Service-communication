using System.Net;
using System.Net.Http.Headers;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Operations;

/// <summary>
/// Sondes de santé et limite générale de requêtes : ce que voient
/// l'hébergeur (le service est-il vivant, prêt ?) et un client trop pressé.
/// </summary>
public sealed class OperationsTests
{
    private const string Session = "/api/v1/communication/session";

    /// <summary>Le service avec une limite basse : 3 requêtes par compte, sans recharge pendant le test.</summary>
    private sealed class LimitedApi : CommunicationApiFactory
    {
        public const int Limit = 3;

        protected override int RequestsPerMinute => Limit;
    }

    private static HttpClient As(CommunicationApiFactory api, string token)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Vivant_meme_sans_base_mais_pas_pret()
    {
        // La fabrique de base pointe vers une base qui n'existe pas.
        using var api = new CommunicationApiFactory();
        using var anonymous = api.CreateClient();

        var live = await anonymous.GetAsync("/health/live");
        var ready = await anonymous.GetAsync("/health/ready");

        // Vivant : pas de redémarrage pour une base lente. Pas prêt : plus de trafic.
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        // Sonde publique : aucun détail sur la panne (adresse, message d'erreur).
        Assert.Equal("Unhealthy", await ready.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Au_dela_de_la_limite_un_compte_est_freine_avec_un_code_clair()
    {
        using var api = new LimitedApi();
        using var guest = As(api, TestTokens.Client(Guid.NewGuid().ToString()));

        for (var i = 0; i < LimitedApi.Limit; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await guest.GetAsync(Session)).StatusCode);
        }
        var refused = await guest.GetAsync(Session);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("API_RATE_LIMIT_EXCEEDED", await refused.ProblemCodeAsync());
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero, "L'appli doit savoir quand réessayer.");
    }

    [Fact]
    public async Task La_limite_est_par_compte_un_voisin_trop_presse_ne_bloque_pas_les_autres()
    {
        using var api = new LimitedApi();
        using var noisy = As(api, TestTokens.Client(Guid.NewGuid().ToString()));
        using var other = As(api, TestTokens.Employee(subject: Guid.NewGuid().ToString()).Token);

        for (var i = 0; i <= LimitedApi.Limit; i++)
        {
            await noisy.GetAsync(Session);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await noisy.GetAsync(Session)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync(Session)).StatusCode);
    }

    [Fact]
    public async Task Les_sondes_de_sante_ne_sont_jamais_limitees()
    {
        using var api = new LimitedApi();
        using var probe = api.CreateClient();

        for (var i = 0; i < LimitedApi.Limit * 4; i++)
        {
            Assert.Equal(HttpStatusCode.OK, (await probe.GetAsync("/health/live")).StatusCode);
        }
    }

    [Fact]
    public async Task Sans_jeton_valide_les_essais_en_rafale_sont_aussi_freines()
    {
        using var api = new LimitedApi();
        using var forger = As(api, "jeton.invente.x");

        for (var i = 0; i < LimitedApi.Limit; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await forger.GetAsync(Session)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await forger.GetAsync(Session)).StatusCode);
    }
}

/// <summary>La sonde « prêt » sur une vraie base qui répond.</summary>
[Collection(PostgresTestGroup.Name)]
public sealed class ReadinessWithDatabaseTests(PostgresFixture database)
{
    [Fact]
    public async Task Pret_quand_la_base_repond()
    {
        using var api = new CallsApi(database);
        using var probe = api.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await probe.GetAsync("/health/ready")).StatusCode);
    }
}
