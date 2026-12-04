using System.Net;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Security;

/// <summary>
/// Les périmètres et les droits du personnel. Le jeton dit QUI appelle ; la
/// copie locale des droits dit ce qu'un employé peut faire, et dans QUEL
/// hôtel. Ces tests passent par de vraies routes et une vraie base.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class PolicyTests(PostgresFixture database)
{
    private const string Prefix = CallEndpoints.Prefix;

    // Une route par permission du personnel.
    private const string CallsUrl = $"{Prefix}/hotel/calls";                 // calls.answer
    private const string LinesUrl = $"{Prefix}/hotel/lines";                 // calls.manage
    private const string ConversationsUrl = $"{Prefix}/hotel/conversations"; // messages.reply

    private const string SupportUrl = $"{Prefix}/support/conversations";
    private const string GuestUrl = $"{Prefix}/client/conversations";

    /// <summary>Les trois permissions du personnel que ce service connaît.</summary>
    private static readonly string[] AllPermissions = ["calls.answer", "calls.manage", "messages.reply"];

    private static async Task<HttpResponseMessage> Get(HttpClient client, string url, string? hotel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (hotel is not null)
        {
            request.Headers.Add("X-Establishment-Id", hotel);
        }
        return await client.SendAsync(request);
    }

    /// <summary>Un employé avec son seul jeton : l'hôtel et les droits sont posés par chaque test.</summary>
    private static HttpClient Staff(CallsApi api, Guid subject) =>
        api.ClientFor(TestTokens.Employee(hotelPublicId: null, subject: subject.ToString()).Token);

    // ------------------------------------------------- Personnel : hôtel et permission

    [Theory]
    [InlineData(CallsUrl, "calls.answer")]
    [InlineData(LinesUrl, "calls.manage")]
    [InlineData(ConversationsUrl, "messages.reply")]
    public async Task Chaque_route_de_l_hotel_demande_sa_permission_et_seulement_elle(string url, string permission)
    {
        using var api = new CallsApi(database);
        var (hotel, allowed, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, allowed, [permission]);
        // Toutes les AUTRES permissions de ce service, mais pas celle-ci.
        await api.GrantAsync(hotel, other, [.. AllPermissions.Where(p => p != permission)]);

        Assert.Equal(HttpStatusCode.OK, (await Get(Staff(api, allowed), url, hotel.ToString())).StatusCode);
        var refused = await Get(Staff(api, other), url, hotel.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("INSUFFICIENT_PERMISSION", await refused.ProblemCodeAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("7")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Sans_hotel_lisible_dans_l_en_tete_l_employe_est_refuse(string? header)
    {
        // « 7 » : l'ancien identifiant numérique interne n'est jamais un hôtel.
        using var api = new CallsApi(database);
        var person = Guid.NewGuid();
        await api.GrantAsync(Guid.NewGuid(), person, ["calls.answer"]);

        var response = await Get(Staff(api, person), CallsUrl, header);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_REQUIRED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task L_hotel_ne_se_donne_pas_dans_l_URL_hors_du_temps_reel()
    {
        using var api = new CallsApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["calls.answer"]);

        var response = await Staff(api, person).GetAsync($"{CallsUrl}?establishmentId={hotel}");
        Assert.Equal("ESTABLISHMENT_REQUIRED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_employe_qui_met_l_hotel_d_un_autre_dans_l_en_tete_est_refuse()
    {
        using var api = new CallsApi(database);
        var (mine, theirs, person) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(mine, person, [], isOwner: true);

        var response = await Get(Staff(api, person), LinesUrl, theirs.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_ACCESS_DENIED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Sans_droits_connus_pour_lui_l_employe_est_refuse()
    {
        // Le message de droits n'est pas (encore) arrivé : fermé par défaut.
        using var api = new CallsApi(database);

        var response = await Get(Staff(api, Guid.NewGuid()), CallsUrl, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_ACCESS_DENIED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_proprietaire_a_toutes_les_permissions_sans_qu_elles_soient_ecrites()
    {
        using var api = new CallsApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, [], isOwner: true);
        using var owner = Staff(api, person);

        foreach (var url in new[] { CallsUrl, LinesUrl, ConversationsUrl })
        {
            Assert.Equal(HttpStatusCode.OK, (await Get(owner, url, hotel.ToString())).StatusCode);
        }
    }

    [Fact]
    public async Task Un_acces_retire_ferme_la_porte_tout_de_suite()
    {
        using var api = new CallsApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["calls.answer"], revision: 1);
        using var client = Staff(api, person);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, CallsUrl, hotel.ToString())).StatusCode);

        await api.GrantAsync(hotel, person, ["calls.answer"], revoked: true, revision: 2);

        // Même jeton, toujours valide : c'est la copie des droits qui décide.
        var response = await Get(client, CallsUrl, hotel.ToString());
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("ESTABLISHMENT_ACCESS_DENIED", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_ancien_message_arrive_en_retard_ne_rend_pas_des_droits_retires()
    {
        using var api = new CallsApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, ["calls.answer"], revoked: true, revision: 5);

        // Révision 4, plus ancienne, qui donnait des droits : ignorée.
        var applied = await api.GrantAsync(hotel, person, ["calls.answer"], isOwner: true, revision: 4);

        Assert.False(applied);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(Staff(api, person), CallsUrl, hotel.ToString())).StatusCode);
    }

    [Fact]
    public async Task Les_droits_d_un_hotel_ne_valent_pas_pour_un_autre()
    {
        // Même personne, deux hôtels : gérant dans l'un, simple décroché dans l'autre.
        using var api = new CallsApi(database);
        var (first, second, person) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(first, person, [], isOwner: true);
        await api.GrantAsync(second, person, ["calls.answer"]);
        using var client = Staff(api, person);

        Assert.Equal(HttpStatusCode.OK, (await Get(client, LinesUrl, first.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, LinesUrl, second.ToString())).StatusCode);
    }

    [Fact]
    public async Task Un_message_de_droits_incoherent_est_refuse_net()
    {
        using var api = new CallsApi(database);

        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.Empty, Guid.NewGuid(), ["calls.answer"]));
        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.NewGuid(), Guid.NewGuid(), ["calls.answer"], revision: -1));
        await Assert.ThrowsAsync<ArgumentException>(() => api.GrantAsync(Guid.NewGuid(), Guid.NewGuid(), [new string('x', 101)]));
    }

    // ------------------------------------------------- Trois périmètres étanches

    [Fact]
    public async Task Un_voyageur_n_entre_ni_chez_l_hotel_ni_au_support()
    {
        using var api = new CallsApi(database);
        using var guest = api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.OK, (await Get(guest, GuestUrl, hotel: null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(guest, CallsUrl, TestTokens.HotelPublicId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(guest, SupportUrl, hotel: null)).StatusCode);
    }

    [Fact]
    public async Task Un_agent_ATOO_n_entre_qu_au_support()
    {
        // Même avec un hôtel dans l'en-tête, et même si des droits y étaient
        // enregistrés pour son compte : un agent n'est pas du personnel.
        using var api = new CallsApi(database);
        var (hotel, agent) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, agent, [], isOwner: true);
        using var client = api.ClientFor(TestTokens.AtooAgent(agent.ToString()));

        Assert.Equal(HttpStatusCode.OK, (await Get(client, SupportUrl, hotel: null)).StatusCode);
        foreach (var url in new[] { CallsUrl, LinesUrl, ConversationsUrl })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, url, hotel.ToString())).StatusCode);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(client, GuestUrl, hotel: null)).StatusCode);
    }

    [Fact]
    public async Task Un_employe_meme_proprietaire_n_entre_pas_au_support_ATOO_ni_chez_les_voyageurs()
    {
        using var api = new CallsApi(database);
        var (hotel, person) = (Guid.NewGuid(), Guid.NewGuid());
        await api.GrantAsync(hotel, person, [], isOwner: true);
        using var owner = Staff(api, person);

        Assert.Equal(HttpStatusCode.Forbidden, (await Get(owner, SupportUrl, hotel.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(owner, GuestUrl, hotel.ToString())).StatusCode);
    }
}
