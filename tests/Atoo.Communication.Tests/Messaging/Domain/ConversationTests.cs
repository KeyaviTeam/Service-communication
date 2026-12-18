using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Tests.Calls.Domain;

namespace Atoo.Communication.Tests.Messaging.Domain;

/// <summary>Les règles des conversations, sans base ni réseau.</summary>
public sealed class ConversationTests
{
    private static readonly DateTimeOffset Now = Given.Now;
    private static readonly Guid Agent = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    private static Conversation StayConversation(bool cancelled = false) =>
        Conversation.ForStay(Given.Stay() with { IsCancelled = cancelled }, Given.Guest, Now);

    private static Message Numbered(Message message, long number)
    {
        message.Number = number;
        return message;
    }

    // ------------------------------------------------------- Qui est qui

    [Fact]
    public void Sejour_le_voyageur_et_son_hotel_seulement()
    {
        var conversation = StayConversation();

        Assert.Equal(ConversationSide.Guest, conversation.SideOf(Participant.Guest(Given.Guest)));
        Assert.Equal(ConversationSide.Hotel, conversation.SideOf(Participant.HotelEmployee(Given.Awa, Given.Hotel)));
        Assert.Null(conversation.SideOf(Participant.Guest(Guid.NewGuid())));
        Assert.Null(conversation.SideOf(Participant.HotelEmployee(Given.Awa, Given.OtherHotel)));
        // ATOO ne lit pas les échanges entre un voyageur et son hôtel.
        Assert.Null(conversation.SideOf(Participant.AtooAgent(Agent)));
    }

    [Fact]
    public void Support_voyageur_le_voyageur_et_ATOO_jamais_un_hotel()
    {
        var conversation = Conversation.ForGuestSupport(Given.Guest, Now);

        Assert.Equal(ConversationSide.Guest, conversation.SideOf(Participant.Guest(Given.Guest)));
        Assert.Equal(ConversationSide.Atoo, conversation.SideOf(Participant.AtooAgent(Agent)));
        Assert.Null(conversation.SideOf(Participant.Guest(Guid.NewGuid())));
        Assert.Null(conversation.SideOf(Participant.HotelEmployee(Given.Awa, Given.Hotel)));
    }

    [Fact]
    public void Support_hotel_l_hotel_et_ATOO_jamais_un_voyageur()
    {
        var conversation = Conversation.ForHotelSupport(Given.Hotel, Now);

        Assert.Equal(ConversationSide.Hotel, conversation.SideOf(Participant.HotelEmployee(Given.Awa, Given.Hotel)));
        Assert.Equal(ConversationSide.Atoo, conversation.SideOf(Participant.AtooAgent(Agent)));
        Assert.Null(conversation.SideOf(Participant.HotelEmployee(Given.Awa, Given.OtherHotel)));
        Assert.Null(conversation.SideOf(Participant.Guest(Given.Guest)));
        Assert.Equal(ConversationSide.Hotel, conversation.RequesterSide);
        Assert.Equal(ConversationSide.Atoo, conversation.TeamSide);
    }

    // ------------------------------------------------------- Écrire

    [Fact]
    public void Ecrire_met_a_jour_l_apercu_et_le_a_traiter()
    {
        var conversation = StayConversation();

        var message = conversation.Post(ConversationSide.Guest, Given.Guest, "  Bonjour,\nun lit bébé ?  ", Guid.NewGuid(), null, Now);

        Assert.Equal("Bonjour,\nun lit bébé ?", message.Text);
        Assert.Equal("Bonjour, un lit bébé ?", conversation.LastMessagePreview);
        Assert.True(conversation.IsAwaitingTeam);

        conversation.Post(ConversationSide.Hotel, Given.Awa, "Bien sûr.", Guid.NewGuid(), null, Now);
        Assert.False(conversation.IsAwaitingTeam);
    }

    [Fact]
    public void Traite_sans_repondre_sort_des_a_traiter_jusqu_au_prochain_message_du_voyageur()
    {
        var conversation = StayConversation();
        conversation.Post(ConversationSide.Guest, Given.Guest, "Un lit bébé ?", Guid.NewGuid(), null, Now);

        // Le voyageur ne peut pas se « traiter » lui-même.
        Assert.Throws<Atoo.Communication.Api.Common.RuleException>(() => conversation.MarkHandled(ConversationSide.Guest, Now));

        Assert.True(conversation.MarkHandled(ConversationSide.Hotel, Now.AddMinutes(1)));
        Assert.False(conversation.IsAwaitingTeam);
        // Déjà traitée : rien ne change.
        Assert.False(conversation.MarkHandled(ConversationSide.Hotel, Now.AddMinutes(2)));

        conversation.Post(ConversationSide.Guest, Given.Guest, "Et une bouilloire ?", Guid.NewGuid(), null, Now.AddMinutes(3));
        Assert.True(conversation.IsAwaitingTeam);
    }

    [Fact]
    public void Apres_l_heure_de_depart_le_voyageur_n_ecrit_plus_mais_l_hotel_si()
    {
        var departure = Now.AddHours(2);
        var conversation = Conversation.ForStay(Given.Stay() with { GuestContactEndsAt = departure }, Given.Guest, Now);
        var after = departure.AddMinutes(1);

        Assert.True(conversation.CanWrite(ConversationSide.Guest, Now));
        Assert.False(conversation.CanWrite(ConversationSide.Guest, after));
        Assert.Equal(departure, conversation.WritableUntilFor(ConversationSide.Guest));
        Assert.Equal(RuleCode.ConversationClosed, Given.Refusal(() =>
            conversation.Post(ConversationSide.Guest, Given.Guest, "Encore là ?", Guid.NewGuid(), null, after)));

        // Objet oublié : l'hôtel écrit encore, dans la limite des 7 jours après le départ.
        Assert.True(conversation.CanWrite(ConversationSide.Hotel, after));
        Assert.Equal(conversation.WritableUntil, conversation.WritableUntilFor(ConversationSide.Hotel));
        conversation.Post(ConversationSide.Hotel, Given.Awa, "Vous avez oublié un chargeur.", Guid.NewGuid(), null, after);
    }

    [Fact]
    public void Une_prolongation_rouvre_l_envoi_au_voyageur()
    {
        var conversation = Conversation.ForStay(Given.Stay() with { GuestContactEndsAt = Now }, Given.Guest, Now);

        conversation.FollowStay(Given.Stay().CheckOut.AddDays(1), Now.AddDays(1), TimeZoneInfo.Utc);

        Assert.True(conversation.CanWrite(ConversationSide.Guest, Now.AddHours(1)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n ")]
    public void Un_message_vide_est_refuse(string? text)
    {
        Assert.Equal(RuleCode.MessageEmpty,
            Given.Refusal(() => StayConversation().Post(ConversationSide.Guest, Given.Guest, text, Guid.NewGuid(), null, Now)));
    }

    [Fact]
    public void Deux_mille_caracteres_au_plus()
    {
        var conversation = StayConversation();

        conversation.Post(ConversationSide.Guest, Given.Guest, new string('a', MessageRules.MaxLength), Guid.NewGuid(), null, Now);
        Assert.Equal(RuleCode.MessageTooLong, Given.Refusal(() =>
            conversation.Post(ConversationSide.Guest, Given.Guest, new string('a', MessageRules.MaxLength + 1), Guid.NewGuid(), null, Now)));
    }

    [Fact]
    public void L_apercu_tient_sur_une_ligne_de_80_caracteres()
    {
        var preview = MessageRules.Preview(new string('a', 200));

        Assert.Equal(MessageRules.PreviewLength, preview.Length);
        Assert.EndsWith("…", preview, StringComparison.Ordinal);
    }

    [Fact]
    public void Un_message_sans_identifiant_d_application_est_refuse()
    {
        // Sans lui, un renvoi sur mauvais réseau créerait un doublon.
        Assert.Equal(RuleCode.InvalidRequest,
            Given.Refusal(() => StayConversation().Post(ConversationSide.Guest, Given.Guest, "x", Guid.Empty, null, Now)));
    }

    [Fact]
    public void Une_reservation_ne_se_cite_que_dans_un_message_au_support()
    {
        var support = Conversation.ForGuestSupport(Given.Guest, Now);

        Assert.Equal("ATOO-42", support.Post(ConversationSide.Guest, Given.Guest, "x", Guid.NewGuid(), "ATOO-42", Now).ReservationReference);
        Assert.Equal(RuleCode.InvalidRequest, Given.Refusal(() =>
            StayConversation().Post(ConversationSide.Guest, Given.Guest, "x", Guid.NewGuid(), "ATOO-42", Now)));
        Assert.Equal(RuleCode.InvalidRequest, Given.Refusal(() =>
            support.Post(ConversationSide.Atoo, Agent, "x", Guid.NewGuid(), "ATOO-42", Now)));
    }

    [Fact]
    public void Un_cote_etranger_a_la_conversation_ne_peut_pas_ecrire()
    {
        Assert.Throws<ArgumentException>(() =>
            StayConversation().Post(ConversationSide.Atoo, Agent, "x", Guid.NewGuid(), null, Now));
    }

    [Fact]
    public void Trop_de_messages_en_une_minute()
    {
        MessageRules.EnsureCanPost(MessageRules.MaxPerMinute - 1);
        Assert.Equal(RuleCode.TooManyMessages, Given.Refusal(() => MessageRules.EnsureCanPost(MessageRules.MaxPerMinute)));
    }

    // ------------------------------------------------------- Fenêtre

    [Fact]
    public void On_ecrit_jusqu_a_la_fin_du_7e_jour_apres_le_depart_heure_de_l_hotel()
    {
        // Départ le 7 décembre, hôtel à UTC+3 : fermeture le 15 à 0 h locale,
        // soit le 14 à 21 h UTC.
        var plusThree = TimeZoneInfo.CreateCustomTimeZone("UTC+3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
        var conversation = Conversation.ForStay(Given.Stay() with { HotelTimeZone = plusThree }, Given.Guest, Now);
        var closing = new DateTimeOffset(2026, 12, 14, 21, 0, 0, TimeSpan.Zero);

        Assert.True(conversation.CanWrite(closing.AddSeconds(-1)));
        Assert.False(conversation.CanWrite(closing));
        Assert.Equal(RuleCode.ConversationClosed, Given.Refusal(() =>
            conversation.Post(ConversationSide.Hotel, Given.Awa, "x", Guid.NewGuid(), null, closing)));
    }

    [Fact]
    public void On_peut_ecrire_avant_meme_la_confirmation()
    {
        // Demande en attente : on peut poser une question à l'hôtel.
        var conversation = Conversation.ForStay(Given.Stay(isActive: false), Given.Guest, Now);

        Assert.True(conversation.CanWrite(Now));
    }

    [Fact]
    public void Reservation_annulee_lisible_mais_fermee()
    {
        var conversation = StayConversation(cancelled: true);

        Assert.False(conversation.CanWrite(Now));
        Assert.Equal(RuleCode.ConversationClosed, Given.Refusal(() =>
            conversation.Post(ConversationSide.Guest, Given.Guest, "x", Guid.NewGuid(), null, Now)));
    }

    [Fact]
    public void Le_support_est_toujours_ouvert()
    {
        Assert.True(Conversation.ForGuestSupport(Given.Guest, Now).CanWrite(Now.AddYears(5)));
        Assert.True(Conversation.ForHotelSupport(Given.Hotel, Now).CanWrite(Now.AddYears(5)));
    }

    [Fact]
    public void Rafraichir_suit_les_changements_de_la_reservation()
    {
        var conversation = StayConversation();

        conversation.Refresh(Given.Stay() with { IsCancelled = true });

        Assert.False(conversation.CanWrite(Now));
        Assert.Throws<ArgumentException>(() => conversation.Refresh(Given.Stay() with { Reference = "AUTRE-1" }));
    }

    // ------------------------------------------------------- Lu

    [Fact]
    public void Le_repere_de_lecture_ne_recule_jamais()
    {
        var conversation = StayConversation();
        var first = Numbered(conversation.Post(ConversationSide.Guest, Given.Guest, "1", Guid.NewGuid(), null, Now), 1);
        var second = Numbered(conversation.Post(ConversationSide.Guest, Given.Guest, "2", Guid.NewGuid(), null, Now), 2);

        Assert.True(conversation.MarkRead(ConversationSide.Hotel, second));
        Assert.False(conversation.MarkRead(ConversationSide.Hotel, first));

        Assert.Equal(2, conversation.ReadUpTo(ConversationSide.Hotel));
        Assert.Equal(second.Id, conversation.ReadByOtherSide(ConversationSide.Guest));
        Assert.Null(conversation.ReadByOtherSide(ConversationSide.Hotel));
    }

    [Fact]
    public void On_ne_marque_pas_lu_le_message_d_une_autre_conversation()
    {
        var other = StayConversation();
        var foreign = Numbered(other.Post(ConversationSide.Guest, Given.Guest, "x", Guid.NewGuid(), null, Now), 9);

        Assert.Throws<ArgumentException>(() => StayConversation().MarkRead(ConversationSide.Hotel, foreign));
    }
}
