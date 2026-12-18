using System.Net;
using System.Net.Http.Json;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Messaging.Api;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Tests.Support;
using static Atoo.Communication.Tests.Messaging.Api.MessagingScenario;

namespace Atoo.Communication.Tests.Messaging.Api;

/// <summary>
/// Les messages de bout en bout, par l'API, sur une vraie base : le voyageur
/// écrit, l'hôtel voit la conversation « à traiter », lit, répond.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class MessagingFlowTests : IDisposable
{
    private readonly CallsApi _api;
    private readonly MessagingScenario _scenario;

    public MessagingFlowTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _scenario = new MessagingScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    [Fact]
    public async Task Le_voyageur_ecrit_l_hotel_le_voit_a_traiter_lit_et_repond()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        var awa = Guid.NewGuid();
        using var staff = _scenario.Staff(awa);

        var opened = await OpenStayAsync(guest, reference);
        Assert.Equal(ConversationKind.Stay, opened.Kind);
        Assert.True(opened.CanWrite);
        // Une conversation sans message n'encombre pas la boîte de l'hôtel.
        Assert.DoesNotContain(await ListAsync(staff, "hotel/conversations"), c => c.Id == opened.Id);

        var question = await SendAsync(guest, "client", opened.Id, "  Bonjour, le petit-déjeuner est à quelle heure ?  ");
        Assert.Equal("Bonjour, le petit-déjeuner est à quelle heure ?", question.Text);

        // Côté hôtel : « à traiter », un message non lu.
        var inbox = Assert.Single(await ListAsync(staff, "hotel/conversations?filter=to-handle"), c => c.Id == opened.Id);
        Assert.True(inbox.IsAwaitingTeam);
        Assert.Equal(1, inbox.UnreadCount);
        Assert.Equal("Mariam Koné", inbox.GuestName);
        Assert.Null(inbox.GuestId); // l'hôtel n'a pas à connaître le compte du voyageur

        var read = await staff.PostAsJsonAsync($"{Prefix}/hotel/conversations/{opened.Id}/read", new MarkReadRequest(question.Id));
        Assert.Equal(0, (await read.ReadAsync<ConversationView>()).UnreadCount);
        var answer = await SendAsync(staff, "hotel", opened.Id, "De 6 h 30 à 10 h.");
        Assert.Equal(awa, answer.AuthorId); // mon équipe voit qui a répondu

        // Plus « à traiter » : le dernier mot est à l'hôtel.
        Assert.DoesNotContain(await ListAsync(staff, "hotel/conversations?filter=to-handle"), c => c.Id == opened.Id);

        // Côté voyageur : la réponse, sans le nom de l'employé, et « Vu » sur sa question.
        var mine = Assert.Single(await ListAsync(guest, "client/conversations"), c => c.Id == opened.Id);
        Assert.Equal(1, mine.UnreadCount);
        Assert.Equal(question.Id, mine.ReadByOtherSide);
        Assert.Null(mine.GuestName);
        var page = await PageAsync(guest, "client", opened.Id);
        Assert.Equal([answer.Id, question.Id], page.Messages.Select(m => m.Id));
        Assert.All(page.Messages, m => Assert.Null(m.AuthorId));
        Assert.False(page.Messages[0].IsMine);
        Assert.Equal(ConversationSide.Hotel, page.Messages[0].Side);
    }

    [Fact]
    public async Task L_hotel_marque_traite_sans_repondre_et_le_voyageur_ne_le_peut_pas()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        using var staff = _scenario.Staff(Guid.NewGuid());
        var opened = await OpenStayAsync(guest, reference);
        await SendAsync(guest, "client", opened.Id, "Merci pour tout !");

        // Le voyageur ne peut pas sortir sa conversation des « à traiter ».
        var refused = await guest.PostAsync($"{Prefix}/client/conversations/{opened.Id}/handled", null);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);

        var handled = await (await staff.PostAsync($"{Prefix}/hotel/conversations/{opened.Id}/handled", null))
            .ReadAsync<ConversationView>();
        Assert.False(handled.IsAwaitingTeam);
        Assert.NotNull(handled.HandledAt);
        // Enregistré : la boîte de l'hôtel ne la remet pas « à traiter » au rechargement.
        Assert.DoesNotContain(await ListAsync(staff, "hotel/conversations?filter=to-handle"), c => c.Id == opened.Id);
        Assert.Null(Assert.Single(await ListAsync(guest, "client/conversations"), c => c.Id == opened.Id).HandledAt);

        // Un nouveau message du voyageur la remet « à traiter ».
        await SendAsync(guest, "client", opened.Id, "Une dernière question : le parking ?");
        Assert.Contains(await ListAsync(staff, "hotel/conversations?filter=to-handle"), c => c.Id == opened.Id);
    }

    [Fact]
    public async Task Rouvrir_la_conversation_d_un_sejour_rend_la_meme()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();

        var first = await OpenStayAsync(guest, reference);
        var second = await OpenStayAsync(guest, reference);

        Assert.Equal(first.Id, second.Id);
    }

    [Fact]
    public async Task Un_renvoi_n_enregistre_le_message_qu_une_fois_et_ne_previent_qu_une_fois()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        var conversation = await OpenStayAsync(guest, reference);
        var clientMessageId = Guid.NewGuid();

        var first = await PostAsync(guest, "client", conversation.Id, "Merci !", clientMessageId);
        var retry = await PostAsync(guest, "client", conversation.Id, "Merci !", clientMessageId);

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var original = await first.ReadAsync<PostedMessageView>();
        var resent = await retry.ReadAsync<PostedMessageView>();
        Assert.False(resent.Created);
        Assert.Equal(original.Message.Id, resent.Message.Id);
        Assert.Single((await PageAsync(guest, "client", conversation.Id)).Messages);
        Assert.Single(_api.Messages.Received, r => r.ConversationId == conversation.Id);
        Assert.Single(_api.Messages.Pushes, p => p.ConversationId == conversation.Id);
    }

    [Fact]
    public async Task Le_push_va_a_l_autre_cote_jamais_a_l_auteur()
    {
        var (guestId, reference, guest) = await _scenario.GuestAsync();
        using var staff = _scenario.Staff();
        var conversation = await OpenStayAsync(guest, reference);

        await SendAsync(guest, "client", conversation.Id, "Bonjour");
        await SendAsync(staff, "hotel", conversation.Id, "Bonjour, que puis-je pour vous ?");

        var pushes = _api.Messages.Pushes.Where(p => p.ConversationId == conversation.Id).ToList();
        Assert.Equal([ConversationSide.Hotel, ConversationSide.Guest], pushes.Select(p => p.RecipientSide));
        Assert.All(pushes, p => Assert.Equal(guestId, p.GuestId));
        Assert.All(pushes, p => Assert.Equal(_scenario.HotelId, p.HotelId));
    }

    [Fact]
    public async Task Les_messages_se_lisent_par_pages_de_50_du_plus_recent_au_plus_ancien()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        var conversation = await OpenStayAsync(guest, reference);
        var sent = new List<Guid>();
        for (var i = 1; i <= 55; i++)
        {
            sent.Add((await SendAsync(guest, "client", conversation.Id, $"Message {i}")).Id);
            if (i % MessageRules.MaxPerMinute == 0)
            {
                _api.Clock.Advance(TimeSpan.FromSeconds(61)); // rester sous la limite d'envoi
            }
        }

        var first = await PageAsync(guest, "client", conversation.Id);
        var second = await PageAsync(guest, "client", conversation.Id, before: first.Messages[^1].Id);

        Assert.True(first.HasMore);
        Assert.False(second.HasMore);
        Assert.Equal(50, first.Messages.Count);
        Assert.Equal(Enumerable.Reverse(sent), first.Messages.Concat(second.Messages).Select(m => m.Id));
    }

    [Fact]
    public async Task Le_repere_de_lecture_ne_recule_pas_et_n_est_annonce_que_s_il_avance()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        using var staff = _scenario.Staff();
        var conversation = await OpenStayAsync(guest, reference);
        var first = await SendAsync(guest, "client", conversation.Id, "Un");
        var second = await SendAsync(guest, "client", conversation.Id, "Deux");

        await staff.PostAsJsonAsync($"{Prefix}/hotel/conversations/{conversation.Id}/read", new MarkReadRequest(second.Id));
        // Un second appareil, en retard, lit le premier message : rien ne recule.
        var late = await staff.PostAsJsonAsync($"{Prefix}/hotel/conversations/{conversation.Id}/read", new MarkReadRequest(first.Id));

        Assert.Equal(0, (await late.ReadAsync<ConversationView>()).UnreadCount);
        var read = Assert.Single(_api.Messages.Reads, r => r.ConversationId == conversation.Id);
        Assert.Equal(ConversationSide.Hotel, read.Reader);
        Assert.Equal(second.Id, read.LastReadMessageId);
    }

    [Fact]
    public async Task Sept_jours_apres_le_depart_la_conversation_reste_lisible_mais_fermee()
    {
        var (_, reference, guest) = await _scenario.GuestAsync(); // départ dans 2 jours
        var conversation = await OpenStayAsync(guest, reference);
        await SendAsync(guest, "client", conversation.Id, "Merci pour le séjour");

        // Fin du 7e jour après le départ, minuit heure de l'hôtel (UTC ici).
        var today = DateOnly.FromDateTime(_api.Clock.GetUtcNow().UtcDateTime);
        var closesAt = new DateTimeOffset(today.AddDays(2 + 8).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        _api.Clock.SetUtcNow(closesAt.AddMinutes(-1)); // dernière minute : encore ouverte
        await SendAsync(guest, "client", conversation.Id, "Encore un mot");
        _api.Clock.SetUtcNow(closesAt);

        var refused = await PostAsync(guest, "client", conversation.Id, "Trop tard ?");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("CONVERSATION_CLOSED", await refused.ProblemCodeAsync());
        Assert.False((await OpenStayAsync(guest, reference)).CanWrite);
        Assert.Equal(2, (await PageAsync(guest, "client", conversation.Id)).Messages.Count);
    }

    [Fact]
    public async Task Une_reservation_annulee_ferme_la_conversation_des_la_reouverture()
    {
        // Arrivée prévue demain : annulée avant d'avoir eu lieu.
        var (guestId, reference, guest) = await _scenario.GuestAsync(arrivalInDays: 1);
        var conversation = await OpenStayAsync(guest, reference);
        await SendAsync(guest, "client", conversation.Id, "Je peux arriver plus tôt ?");

        // Hébergement annonce l'annulation : la conversation reste lisible, plus d'envoi.
        await _api.PublishAsync("reservation.cancelled",
            TestMessages.Cancelled(_scenario.LastReservationId, reference, _scenario.HotelId, guestId));

        Assert.False((await OpenStayAsync(guest, reference)).CanWrite);
        var refused = await PostAsync(guest, "client", conversation.Id, "Allô ?");
        Assert.Equal("CONVERSATION_CLOSED", await refused.ProblemCodeAsync());
        using var staff = _scenario.Staff();
        var fromHotel = await PostAsync(staff, "hotel", conversation.Id, "Bonjour");
        Assert.Equal("CONVERSATION_CLOSED", await fromHotel.ProblemCodeAsync());
    }

    [Theory]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task Un_message_vide_est_refuse(string? text)
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        var conversation = await OpenStayAsync(guest, reference);

        var response = await PostAsync(guest, "client", conversation.Id, text!);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("MESSAGE_EMPTY", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_message_trop_long_est_refuse_la_limite_exacte_passe()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        var conversation = await OpenStayAsync(guest, reference);

        var atLimit = await PostAsync(guest, "client", conversation.Id, new string('a', MessageRules.MaxLength));
        var tooLong = await PostAsync(guest, "client", conversation.Id, new string('a', MessageRules.MaxLength + 1));

        Assert.Equal(HttpStatusCode.Created, atLimit.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal("MESSAGE_TOO_LONG", await tooLong.ProblemCodeAsync());
    }

    [Fact]
    public async Task Au_dela_de_20_messages_par_minute_l_envoi_est_freine()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        var conversation = await OpenStayAsync(guest, reference);
        for (var i = 0; i < MessageRules.MaxPerMinute; i++)
        {
            await SendAsync(guest, "client", conversation.Id, $"Message {i}");
        }

        var refused = await PostAsync(guest, "client", conversation.Id, "Un de trop");
        _api.Clock.Advance(TimeSpan.FromSeconds(61));
        var later = await PostAsync(guest, "client", conversation.Id, "Une minute plus tard");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.Equal("TOO_MANY_MESSAGES", await refused.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.Created, later.StatusCode);
    }

    [Fact]
    public async Task Le_voyageur_ecrit_au_support_en_citant_SA_reservation_et_ATOO_repond()
    {
        var (guestId, reference, guest) = await _scenario.GuestAsync();
        var agentId = Guid.NewGuid();
        using var agent = _scenario.Agent(agentId);

        var support = await (await guest.GetAsync($"{Prefix}/client/support/conversation")).ReadAsync<ConversationView>();
        var cited = await PostAsync(guest, "client", support.Id, "Problème avec ma réservation", reservationReference: reference);
        Assert.Equal(HttpStatusCode.Created, cited.StatusCode);
        Assert.Equal(reference, (await cited.ReadAsync<PostedMessageView>()).Message.ReservationReference);

        var queued = Assert.Single(await ListAsync(agent, "support/conversations?filter=to-handle&kind=guest"), c => c.Id == support.Id);
        Assert.Equal(guestId, queued.GuestId); // ATOO retrouve le compte du client
        Assert.DoesNotContain(await ListAsync(agent, "support/conversations?kind=hotel"), c => c.Id == support.Id);

        var reply = await SendAsync(agent, "support", support.Id, "Nous regardons cela.");
        Assert.Equal(agentId, reply.AuthorId);
        Assert.DoesNotContain(await ListAsync(agent, "support/conversations?filter=to-handle"), c => c.Id == support.Id);
        var seenByGuest = (await PageAsync(guest, "client", support.Id)).Messages[0];
        Assert.Equal(ConversationSide.Atoo, seenByGuest.Side);
        Assert.Null(seenByGuest.AuthorId);
    }

    [Fact]
    public async Task Citer_la_reservation_d_un_autre_voyageur_est_refuse()
    {
        var (_, someoneElsesReference, _) = await _scenario.GuestAsync();
        var (_, _, guest) = await _scenario.GuestAsync();
        var support = await (await guest.GetAsync($"{Prefix}/client/support/conversation")).ReadAsync<ConversationView>();

        var response = await PostAsync(guest, "client", support.Id, "C'est ma réservation", reservationReference: someoneElsesReference);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
        Assert.Empty((await PageAsync(guest, "client", support.Id)).Messages);
    }

    [Fact]
    public async Task Une_reservation_ne_se_cite_pas_dans_la_conversation_d_un_sejour()
    {
        var (_, reference, guest) = await _scenario.GuestAsync();
        var conversation = await OpenStayAsync(guest, reference);

        var response = await PostAsync(guest, "client", conversation.Id, "À propos de…", reservationReference: reference);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task L_hotel_ecrit_au_support_ATOO_qui_le_voit_dans_la_file_des_hotels()
    {
        using var staff = _scenario.Staff();
        using var agent = _scenario.Agent();

        var support = await (await staff.GetAsync($"{Prefix}/hotel/support/conversation")).ReadAsync<ConversationView>();
        Assert.Equal(ConversationKind.HotelSupport, support.Kind);
        await SendAsync(staff, "hotel", support.Id, "Notre facture du mois est incomplète.");

        var queued = Assert.Single(await ListAsync(agent, "support/conversations?kind=hotel"), c => c.Id == support.Id);
        Assert.Equal(_scenario.HotelId, queued.EstablishmentId);
        Assert.True(queued.IsAwaitingTeam);
        await SendAsync(agent, "support", support.Id, "Nous corrigeons.");

        // Un collègue du même hôtel retrouve la même conversation, avec la réponse.
        using var colleague = _scenario.Staff();
        var again = await (await colleague.GetAsync($"{Prefix}/hotel/support/conversation")).ReadAsync<ConversationView>();
        Assert.Equal(support.Id, again.Id);
        Assert.Equal(1, again.UnreadCount);
        // La conversation de support n'est pas dans la boîte des séjours.
        Assert.DoesNotContain(await ListAsync(staff, "hotel/conversations"), c => c.Id == support.Id);
    }
}
