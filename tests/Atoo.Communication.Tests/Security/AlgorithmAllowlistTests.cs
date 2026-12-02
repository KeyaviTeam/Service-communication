using System.Net;
using System.Net.Http.Headers;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Security;

/// <summary>
/// Secret de 96 octets : assez long pour HS384 et HS512. Avec le secret
/// habituel (42 octets), ces algorithmes échoueraient de toute façon, faute
/// de clé assez longue, et le test ne prouverait rien sur la liste blanche.
/// </summary>
public sealed class LongSecretApiFactory : CommunicationApiFactory
{
    public const string LongSecret =
        "secret-de-test-tres-long-0123456789abcdef-0123456789abcdef-0123456789abcdef-0123456789abcd";

    protected override string JwtSecret => LongSecret;
}

public sealed class AlgorithmAllowlistTests(LongSecretApiFactory factory) : IClassFixture<LongSecretApiFactory>
{
    private async Task<HttpStatusCode> Session(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/communication/session");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await factory.CreateClient().SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task HS256_avec_le_bon_secret_est_accepte()
    {
        var token = TestTokens.Sign(TestTokens.ClientClaims(), secret: LongSecretApiFactory.LongSecret);

        Assert.Equal(HttpStatusCode.OK, await Session(token));
    }

    [Theory]
    [InlineData("HS384")]
    [InlineData("HS512")]
    public async Task Meme_secret_mais_autre_algorithme_est_refuse(string alg)
    {
        // Signature parfaitement valide avec le bon secret : seule la liste
        // blanche (HS256, l'algorithme de Spring) peut refuser ce jeton.
        var token = TestTokens.Sign(TestTokens.ClientClaims(), secret: LongSecretApiFactory.LongSecret, alg: alg);

        Assert.Equal(HttpStatusCode.Unauthorized, await Session(token));
    }
}
