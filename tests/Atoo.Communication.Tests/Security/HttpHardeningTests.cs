using System.Net;
using System.Net.Http.Headers;
using Atoo.Communication.Tests.Support;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Tests.Security;

/// <summary>Protections HTTP valables pour toutes les réponses, même les refus.</summary>
public sealed class HttpHardeningTests(CommunicationApiFactory factory) : IClassFixture<CommunicationApiFactory>
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/api/v1/communication/session")] // sans jeton : réponse 401
    public async Task Chaque_reponse_porte_les_en_tetes_de_protection(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public void Kestrel_ne_s_annonce_pas_et_limite_la_taille_des_requetes()
    {
        // Le serveur de test en mémoire ne passe pas par Kestrel : il
        // n'ajoute jamais d'en-tête « Server » et n'applique aucune limite de
        // taille. Un test HTTP passerait donc toujours, même sans protection.
        // On vérifie à la place la configuration que Kestrel recevra en production.
        var kestrel = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.False(kestrel.AddServerHeader);
        Assert.Equal(64 * 1024, kestrel.Limits.MaxRequestBodySize);
    }

    [Fact]
    public async Task Une_origine_web_autorisee_recoit_le_feu_vert_CORS()
    {
        var response = await Preflight(CommunicationApiFactory.AllowedOrigin);

        Assert.Equal(CommunicationApiFactory.AllowedOrigin,
            response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        // Pas de cookies entre sites : l'authentification passe par l'en-tête.
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact]
    public async Task Une_origine_web_inconnue_est_refusee()
    {
        var response = await Preflight("https://site-malveillant.example");

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task Un_refus_est_au_format_standard_sans_detail_interne()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Client());

        // Route inexistante : la réponse suit le format commun (R6), avec un
        // code stable et un message générique, rien sur l'installation.
        var response = await client.GetAsync("/api/v1/communication/inexistant");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("NOT_FOUND", await response.ProblemCodeAsync());
        Assert.DoesNotContain("Exception", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft.", body, StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> Preflight(string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/communication/session");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        request.Headers.Add("Access-Control-Request-Headers", "authorization");
        return await factory.CreateClient().SendAsync(request);
    }
}
