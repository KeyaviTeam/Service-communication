using System.Security.Claims;
using Atoo.Communication.Api.Realtime;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Realtime;

/// <summary>
/// Qui entre dans quel groupe du canal temps réel. Un groupe donne accès à
/// des messages : chacun ne rejoint que les siens, d'après son jeton.
/// </summary>
public sealed class HubGroupsTests
{
    private static readonly Guid Subject = Guid.NewGuid();
    private static readonly Guid Hotel = Guid.Parse(TestTokens.HotelPublicId);

    private static ClaimsPrincipal User(string principalType, params Claim[] more) => new(new ClaimsIdentity(
        [new Claim(AtooClaims.Subject, Subject.ToString()), new Claim(AtooClaims.PrincipalType, principalType), .. more],
        authenticationType: "test"));

    private static Claim Permission(string permission) => new(AtooClaims.Permissions, permission);

    private static readonly Claim AtHotel = new(AtooClaims.EstablishmentPublicId, TestTokens.HotelPublicId);

    [Fact]
    public void Un_voyageur_ne_rejoint_que_son_propre_groupe()
    {
        Assert.Equal([HubGroups.Guest(Subject)], HubGroups.For(User(PrincipalTypes.Client)));
    }

    [Fact]
    public void Un_employe_qui_repond_aux_messages_recoit_ceux_de_SON_hotel()
    {
        var groups = HubGroups.For(User(PrincipalTypes.Employee, AtHotel, Permission(AtooPermissions.MessagesReply)));

        Assert.Equal([HubGroups.Employee(Subject), HubGroups.HotelMessages(Hotel)], groups);
    }

    [Fact]
    public void Un_employe_sans_messages_reply_ne_recoit_que_ses_appels()
    {
        var groups = HubGroups.For(User(PrincipalTypes.Employee, AtHotel, Permission(AtooPermissions.CallsAnswer)));

        Assert.Equal([HubGroups.Employee(Subject)], groups);
    }

    [Fact]
    public void Un_agent_ATOO_ne_rejoint_le_support_qu_avec_la_permission()
    {
        Assert.Equal([HubGroups.AtooSupport],
            HubGroups.For(User(PrincipalTypes.Backoffice, Permission(AtooPermissions.SupportConversations))));
        Assert.Empty(HubGroups.For(User(PrincipalTypes.Backoffice, Permission("payments.read"))));
    }

    [Fact]
    public void Sans_sujet_UUID_ou_sans_type_connu_aucun_groupe()
    {
        var withoutUuid = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AtooClaims.Subject, "42"), new Claim(AtooClaims.PrincipalType, PrincipalTypes.Client)], "test"));

        Assert.Empty(HubGroups.For(withoutUuid));
        Assert.Empty(HubGroups.For(User("ROBOT")));
        // Employé sans hôtel : il n'a rien à recevoir.
        Assert.Empty(HubGroups.For(User(PrincipalTypes.Employee, Permission(AtooPermissions.MessagesReply))));
    }
}
