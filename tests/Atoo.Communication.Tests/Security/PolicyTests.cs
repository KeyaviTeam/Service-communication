using System.Security.Claims;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Tests.Support;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Atoo.Communication.Tests.Security;

/// <summary>
/// Les trois périmètres (voyageur, hôtel, ATOO) sont étanches : un porteur
/// n'entre jamais dans le périmètre d'un autre.
/// </summary>
public sealed class PolicyTests(CommunicationApiFactory factory) : IClassFixture<CommunicationApiFactory>
{
    private async Task<bool> Allows(string policy, params Claim[] claims)
    {
        var authorization = factory.Services.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "test"));
        return (await authorization.AuthorizeAsync(user, resource: null, policy)).Succeeded;
    }

    private static Claim Type(string principalType) => new(AtooClaims.PrincipalType, principalType);

    private static readonly Claim Hotel = new(AtooClaims.EstablishmentPublicId, TestTokens.HotelPublicId);

    private static Claim Permission(string permission) => new(AtooClaims.Permissions, permission);

    [Fact]
    public async Task Decrocher_demande_la_permission_calls_answer()
    {
        Assert.True(await Allows(AtooPolicies.CallsAnswer,
            Type(PrincipalTypes.Employee), Hotel, Permission(AtooPermissions.CallsAnswer)));
        Assert.False(await Allows(AtooPolicies.CallsAnswer,
            Type(PrincipalTypes.Employee), Hotel, Permission("reservations.read")));
        // La permission seule ne suffit pas : il faut aussi un hôtel.
        Assert.False(await Allows(AtooPolicies.CallsAnswer,
            Type(PrincipalTypes.Employee), Permission(AtooPermissions.CallsAnswer)));
    }

    [Fact]
    public async Task Configurer_les_lignes_demande_calls_manage_et_pas_calls_answer()
    {
        Assert.False(await Allows(AtooPolicies.CallsManage,
            Type(PrincipalTypes.Employee), Hotel, Permission(AtooPermissions.CallsAnswer)));
        Assert.True(await Allows(AtooPolicies.CallsManage,
            Type(PrincipalTypes.Employee), Hotel, Permission(AtooPermissions.CallsManage)));
    }

    [Fact]
    public async Task Le_proprietaire_de_l_hotel_a_toutes_les_permissions()
    {
        var owner = new Claim(AtooClaims.IsOwner, "true");
        Assert.True(await Allows(AtooPolicies.CallsManage, Type(PrincipalTypes.Employee), Hotel, owner));
        Assert.True(await Allows(AtooPolicies.CallsAnswer, Type(PrincipalTypes.Employee), Hotel, owner));
    }

    [Fact]
    public async Task Un_identifiant_d_hotel_qui_n_est_pas_un_UUID_est_refuse()
    {
        // Ancien identifiant numérique interne : jamais accepté comme hôtel.
        Assert.False(await Allows(AtooPolicies.Employee,
            Type(PrincipalTypes.Employee), new Claim(AtooClaims.EstablishmentPublicId, "7")));
    }

    [Fact]
    public async Task Un_voyageur_n_entre_que_dans_le_perimetre_voyageur()
    {
        Assert.True(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Client)));
        Assert.False(await Allows(AtooPolicies.Employee, Type(PrincipalTypes.Client)));
        Assert.False(await Allows(AtooPolicies.Backoffice, Type(PrincipalTypes.Client)));
    }

    [Fact]
    public async Task Un_employe_rattache_a_un_hotel_entre_dans_le_perimetre_hotel()
    {
        Assert.True(await Allows(AtooPolicies.Employee,
            Type(PrincipalTypes.Employee), Hotel));
    }

    [Fact]
    public async Task Un_employe_sans_hotel_est_refuse()
    {
        // Compte tout juste inscrit, pas encore d'établissement : il ne peut
        // parler au nom d'aucun hôtel.
        Assert.False(await Allows(AtooPolicies.Employee, Type(PrincipalTypes.Employee)));
    }

    [Fact]
    public async Task Un_agent_ATOO_n_a_aucun_droit_hotelier()
    {
        Assert.True(await Allows(AtooPolicies.Backoffice, Type(PrincipalTypes.Backoffice)));
        Assert.False(await Allows(AtooPolicies.Employee,
            Type(PrincipalTypes.Backoffice), Hotel));
        Assert.False(await Allows(AtooPolicies.Client, Type(PrincipalTypes.Backoffice)));
    }
}
