using System.Security.Claims;
using Atoo.Communication.Api.Realtime;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Api.Staff;

namespace Atoo.Communication.Tests.Realtime;

/// <summary>
/// Qui entre dans quel groupe du canal temps réel. Un groupe donne accès à
/// des appels ou des messages : chacun ne rejoint que les siens. Pour un
/// employé, ce sont les droits que la politique a VÉRIFIÉS sur l'hôtel
/// désigné (voir CommunicationHubTests).
/// </summary>
public sealed class HubGroupsTests
{
    private static readonly Guid Subject = Guid.NewGuid();
    private static readonly Guid Hotel = Guid.NewGuid();

    private static ClaimsPrincipal User(string kind, string? subject = null) => new(new ClaimsIdentity(
        [new Claim(AtooClaims.Subject, subject ?? Subject.ToString()), new Claim(AtooClaims.Kind, kind)],
        authenticationType: "test"));

    private static StaffAccess Rights(params string[] permissions) => StaffAccess.Known(Hotel, Subject, isOwner: false, permissions);

    [Fact]
    public void Un_voyageur_ne_rejoint_que_son_propre_groupe()
    {
        Assert.Equal([HubGroups.Guest(Subject)], HubGroups.For(User(CallerKinds.Guest), verifiedStaff: null));
        // Même si des droits vérifiés traînaient dans la requête.
        Assert.Equal([HubGroups.Guest(Subject)], HubGroups.For(User(CallerKinds.Guest), Rights(AtooPermissions.MessagesReply)));
    }

    [Fact]
    public void Un_employe_qui_decroche_et_repond_recoit_ses_appels_et_les_messages_de_l_hotel_verifie()
    {
        var groups = HubGroups.For(User(CallerKinds.Staff), Rights(AtooPermissions.CallsAnswer, AtooPermissions.MessagesReply));

        Assert.Equal([HubGroups.Employee(Hotel, Subject), HubGroups.HotelMessages(Hotel)], groups);
    }

    [Fact]
    public void Un_employe_sans_messages_reply_ne_recoit_que_ses_appels()
    {
        Assert.Equal([HubGroups.Employee(Hotel, Subject)], HubGroups.For(User(CallerKinds.Staff), Rights(AtooPermissions.CallsAnswer)));
    }

    [Fact]
    public void Un_employe_sans_calls_answer_ne_recoit_que_les_messages()
    {
        Assert.Equal([HubGroups.HotelMessages(Hotel)], HubGroups.For(User(CallerKinds.Staff), Rights(AtooPermissions.MessagesReply)));
    }

    [Fact]
    public void Le_proprietaire_recoit_tout_dans_son_hotel()
    {
        var owner = StaffAccess.Known(Hotel, Subject, isOwner: true, []);

        Assert.Equal([HubGroups.Employee(Hotel, Subject), HubGroups.HotelMessages(Hotel)], HubGroups.For(User(CallerKinds.Staff), owner));
    }

    [Fact]
    public void Des_droits_retires_ne_donnent_aucun_groupe()
    {
        var revoked = StaffAccess.Known(Hotel, Subject, isOwner: true, [AtooPermissions.MessagesReply], revoked: true);

        Assert.Empty(HubGroups.For(User(CallerKinds.Staff), revoked));
    }

    [Fact]
    public void Un_employe_sans_droits_verifies_ne_recoit_rien()
    {
        Assert.Empty(HubGroups.For(User(CallerKinds.Staff), verifiedStaff: null));
    }

    [Fact]
    public void Un_agent_ATOO_ne_rejoint_que_le_support()
    {
        Assert.Equal([HubGroups.AtooSupport], HubGroups.For(User(CallerKinds.Agent), verifiedStaff: null));
    }

    [Fact]
    public void Sans_sujet_UUID_ou_sans_nature_connue_aucun_groupe()
    {
        Assert.Empty(HubGroups.For(User(CallerKinds.Guest, subject: "42"), verifiedStaff: null));
        Assert.Empty(HubGroups.For(User("SERVICE"), Rights(AtooPermissions.CallsAnswer)));
    }
}
