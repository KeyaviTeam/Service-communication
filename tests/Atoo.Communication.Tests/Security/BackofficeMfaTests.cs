using System.Net;
using System.Net.Http.Headers;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Security;

/// <summary>Service configuré comme Spring quand le second facteur est exigé.</summary>
public sealed class MfaRequiredApiFactory : CommunicationApiFactory
{
    protected override bool BackofficeMfaRequired => true;
}

public sealed class BackofficeMfaTests(MfaRequiredApiFactory factory) : IClassFixture<MfaRequiredApiFactory>
{
    private static Dictionary<string, object> BackofficeClaims(bool? mfa)
    {
        var claims = TestTokens.ClientClaims();
        claims["principalType"] = "BACKOFFICE";
        claims.Remove("clientId");
        claims["backofficeUserId"] = 3L;
        if (mfa is not null)
        {
            claims["mfa"] = mfa.Value;
        }
        return claims;
    }

    private async Task<HttpStatusCode> Session(Dictionary<string, object> claims)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/communication/session");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Sign(claims));
        return (await factory.CreateClient().SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task Un_agent_ATOO_connecte_avec_second_facteur_est_accepte()
    {
        Assert.Equal(HttpStatusCode.OK, await Session(BackofficeClaims(mfa: true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Un_agent_ATOO_sans_second_facteur_est_refuse(bool? mfa)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, await Session(BackofficeClaims(mfa)));
    }

    [Fact]
    public async Task L_exigence_ne_touche_pas_les_voyageurs()
    {
        Assert.Equal(HttpStatusCode.OK, await Session(TestTokens.ClientClaims()));
    }
}
