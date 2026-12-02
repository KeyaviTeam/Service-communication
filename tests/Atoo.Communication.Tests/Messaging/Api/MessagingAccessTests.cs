using System.Net;
using System.Net.Http.Json;
using Atoo.Communication.Api.Messaging.Api;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Tests.Support;
using static Atoo.Communication.Tests.Messaging.Api.MessagingScenario;

namespace Atoo.Communication.Tests.Messaging.Api;

/// <summary>
/// Sécurité des messages : chacun ne voit QUE ses conversations. Une
/// conversation où l'on n'a pas sa place répond « introuvable » (404), sans
/// confirmer qu'elle existe ; une permission manquante répond 403.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class MessagingAccessTests : IDisposable
{
    private readonly CallsApi _api;
    private readonly MessagingScenario _scenario;
    private readonly MessagingScenario _otherHotel;

    public MessagingAccessTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _scenario = new MessagingScenario(_api);
        _otherHotel = new MessagingScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    /// <summary>Une conversation de séjour avec un message du voyageur.</summary>
    private async Task<(Guid ConversationId, Guid MessageId)> StayConversationAsync()
    {
        var (_, reference, guest) = _scenario.Guest();
        var conversation = await OpenStayAsync(guest, reference);
        var message = await SendAsync(guest, "client", conversation.Id, "Bonjour");
        return (conversation.Id, message.Id);
    }

    /// <summary>Les quatre routes d'une conversation : lire, page, écrire, marquer lu.</summary>
    private static async Task AssertNoAccessAsync(HttpClient intruder, string side, Guid conversationId, Guid messageId)
    {
        var path = $"{Prefix}/{side}/conversations/{conversationId}";
        var responses = new[]
        {
            await intruder.GetAsync(path),
            await intruder.GetAsync($"{path}/messages"),
            await PostAsync(intruder, side, conversationId, "Je m'invite"),
            await intruder.PostAsJsonAsync($"{path}/read", new MarkReadRequest(messageId)),
        };
        foreach (var response in responses)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("CONVERSATION_NOT_FOUND", await response.ProblemCodeAsync());
        }
    }

    [Fact]
    public async Task Un_autre_voyageur_ne_voit_rien_de_la_conversation()
    {
        var (conversationId, messageId) = await StayConversationAsync();
        var (_, _, stranger) = _scenario.Guest();

        await AssertNoAccessAsync(stranger, "client", conversationId, messageId);
        Assert.DoesNotContain(await ListAsync(stranger, "client/conversations"), c => c.Id == conversationId);
    }

    [Fact]
    public async Task Un_autre_hotel_ne_voit_rien_de_la_conversation()
    {
        var (conversationId, messageId) = await StayConversationAsync();
        using var otherStaff = _otherHotel.Staff();

        await AssertNoAccessAsync(otherStaff, "hotel", conversationId, messageId);
        Assert.DoesNotContain(await ListAsync(otherStaff, "hotel/conversations"), c => c.Id == conversationId);
    }

    [Fact]
    public async Task ATOO_ne_lit_pas_les_conversations_entre_un_voyageur_et_son_hotel()
    {
        var (conversationId, messageId) = await StayConversationAsync();
        using var agent = _scenario.Agent();

        await AssertNoAccessAsync(agent, "support", conversationId, messageId);
        Assert.DoesNotContain(await ListAsync(agent, "support/conversations"), c => c.Id == conversationId);
    }

    [Fact]
    public async Task L_hotel_ne_lit_pas_le_support_d_un_voyageur_ni_un_voyageur_celui_d_un_hotel()
    {
        var (_, _, guest) = _scenario.Guest();
        var guestSupport = await (await guest.GetAsync($"{Prefix}/client/support/conversation")).ReadAsync<ConversationView>();
        var guestMessage = await SendAsync(guest, "client", guestSupport.Id, "Aide");
        using var staff = _scenario.Staff();
        var hotelSupport = await (await staff.GetAsync($"{Prefix}/hotel/support/conversation")).ReadAsync<ConversationView>();
        var hotelMessage = await SendAsync(staff, "hotel", hotelSupport.Id, "Aide");

        await AssertNoAccessAsync(staff, "hotel", guestSupport.Id, guestMessage.Id);
        await AssertNoAccessAsync(guest, "client", hotelSupport.Id, hotelMessage.Id);
        // Le support d'un hôtel n'est pas celui d'un autre.
        using var otherStaff = _otherHotel.Staff();
        await AssertNoAccessAsync(otherStaff, "hotel", hotelSupport.Id, hotelMessage.Id);
    }

    [Fact]
    public async Task Un_voyageur_n_ouvre_pas_la_conversation_d_une_reservation_qui_n_est_pas_la_sienne()
    {
        var (_, reference, _) = _scenario.Guest();
        var (_, _, stranger) = _scenario.Guest();

        var response = await stranger.GetAsync($"{Prefix}/client/stays/{reference}/conversation");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_employe_sans_la_permission_messages_reply_est_refuse()
    {
        var (conversationId, _) = await StayConversationAsync();
        using var housekeeping = _scenario.Staff(permissions: [AtooPermissions.CallsAnswer]);

        Assert.Equal(HttpStatusCode.Forbidden, (await housekeeping.GetAsync($"{Prefix}/hotel/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await housekeeping.GetAsync($"{Prefix}/hotel/conversations/{conversationId}/messages")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(housekeeping, "hotel", conversationId, "Bonjour")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await housekeeping.GetAsync($"{Prefix}/hotel/support/conversation")).StatusCode);
    }

    [Fact]
    public async Task Un_agent_ATOO_sans_la_permission_support_est_refuse()
    {
        using var accountant = _scenario.Agent(permissions: ["payments.read"]);

        Assert.Equal(HttpStatusCode.Forbidden, (await accountant.GetAsync($"{Prefix}/support/conversations")).StatusCode);
    }

    [Fact]
    public async Task Chaque_cote_n_entre_que_par_sa_porte()
    {
        var (_, _, guest) = _scenario.Guest();
        using var staff = _scenario.Staff();
        using var agent = _scenario.Agent();

        // Un voyageur n'est ni un hôtel ni ATOO, et inversement.
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync($"{Prefix}/hotel/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync($"{Prefix}/support/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"{Prefix}/client/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync($"{Prefix}/support/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"{Prefix}/client/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync($"{Prefix}/hotel/conversations")).StatusCode);
    }

    [Fact]
    public async Task Sans_jeton_rien_ne_repond()
    {
        using var anonymous = _api.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Prefix}/client/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Prefix}/hotel/conversations")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Prefix}/support/conversations")).StatusCode);
    }

    [Fact]
    public async Task Marquer_lu_un_message_d_une_autre_conversation_est_refuse()
    {
        var (_, foreignMessageId) = await StayConversationAsync();
        var (conversationId, _) = await StayConversationAsync();
        using var staff = _scenario.Staff();

        var response = await staff.PostAsJsonAsync(
            $"{Prefix}/hotel/conversations/{conversationId}/read", new MarkReadRequest(foreignMessageId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_api.Messages.Reads);
    }

    [Fact]
    public async Task Une_page_ne_part_pas_d_un_message_d_une_autre_conversation()
    {
        var (_, foreignMessageId) = await StayConversationAsync();
        var (conversationId, _) = await StayConversationAsync();
        using var staff = _scenario.Staff();

        var response = await staff.GetAsync($"{Prefix}/hotel/conversations/{conversationId}/messages?before={foreignMessageId}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("hotel/conversations?filter=nimporte")]
    [InlineData("support/conversations?kind=stay")]
    public async Task Un_filtre_inconnu_est_refuse_plutot_qu_ignore(string path)
    {
        using var client = path.StartsWith("hotel", StringComparison.Ordinal) ? _scenario.Staff() : _scenario.Agent();

        var response = await client.GetAsync($"{Prefix}/{path}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_texte_n_est_jamais_interprete_il_revient_tel_quel()
    {
        var (_, reference, guest) = _scenario.Guest();
        var conversation = await OpenStayAsync(guest, reference);
        const string Hostile = "<script>alert(1)</script>'; DROP TABLE message; --";

        await SendAsync(guest, "client", conversation.Id, Hostile);

        // Stocké et rendu à l'identique : c'est l'application qui l'affiche comme du texte.
        Assert.Equal(Hostile, (await PageAsync(guest, "client", conversation.Id)).Messages[0].Text);
    }
}
