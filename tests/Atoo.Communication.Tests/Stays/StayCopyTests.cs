using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Stays;

/// <summary>
/// La copie locale des séjours, tenue par les messages d'Hébergement
/// (file <c>communication.reservation-events</c>). On l'observe comme le
/// voyageur : sa conversation avec l'hôtel (existe-t-elle, peut-il écrire ?)
/// et la possibilité d'appeler (dans la plage de dates, ou non).
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class StayCopyTests(PostgresFixture database) : IDisposable
{
    private const string Prefix = "/api/v1/communication";

    private readonly CallsApi _api = new(database);
    private readonly Guid _hotel = Guid.NewGuid();

    public void Dispose() => _api.Dispose();

    private DateOnly Today => DateOnly.FromDateTime(_api.Clock.GetUtcNow().UtcDateTime);

    /// <summary>Une réservation neuve : identifiant, référence unique, voyageur et son appli.</summary>
    private (Guid Reservation, string Reference, Guid Guest, HttpClient Client) NewReservation()
    {
        var guest = Guid.NewGuid();
        return (Guid.NewGuid(), $"R-{Guid.NewGuid():N}"[..20].ToUpperInvariant(), guest, _api.ClientFor(TestTokens.Client(guest.ToString())));
    }

    private Task<MessageOutcome> ConfirmAsync(Guid reservation, string reference, Guid? guest, DateOnly checkIn, DateOnly checkOut,
        DateTimeOffset? occurredAt = null, string? name = "Mariam Koné") =>
        _api.PublishAsync(TestMessages.Envelope("reservation.confirmed",
            TestMessages.Confirmed(reservation, reference, _hotel, guest, checkIn, checkOut, name), occurredAt: occurredAt));

    private static async Task<HttpResponseMessage> ConversationAsync(HttpClient guest, string reference) =>
        await guest.GetAsync($"{Prefix}/client/stays/{reference}/conversation");

    /// <summary>
    /// Le nom que la réception voit (le voyageur, lui, ne reçoit pas son propre
    /// nom). Le voyageur écrit d'abord : la réception ne liste que les
    /// conversations qui ont un message.
    /// </summary>
    private async Task<string?> NameSeenByHotelAsync(HttpClient guest, string reference)
    {
        var conversation = await BodyAsync(await ConversationAsync(guest, reference));
        var sent = await guest.PostAsJsonAsync($"{Prefix}/client/conversations/{conversation.GetProperty("id").GetGuid()}/messages",
            new { clientMessageId = Guid.NewGuid(), text = "Bonjour" });
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);

        using var staff = _api.ClientFor(TestTokens.Employee(_hotel.ToString(), ["messages.reply"], subject: Guid.NewGuid().ToString()));
        var list = await BodyAsync(await staff.GetAsync($"{Prefix}/hotel/conversations"));
        return list.EnumerateArray().Single(c => c.GetProperty("reservationReference").GetString() == reference)
            .GetProperty("guestName").GetString();
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>
    /// La plage d'appel est-elle ouverte ? L'hôtel n'a pas de ligne d'entrée :
    /// « NO_GUEST_LINE » veut donc dire « plage ouverte », jugée avant.
    /// </summary>
    private static async Task<string?> CallReasonAsync(HttpClient guest, string reference)
    {
        var response = await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("reason").GetString();
    }

    // ------------------------------------------------------------ Ce que voit le voyageur

    [Fact]
    public async Task Une_reservation_confirmee_ouvre_la_conversation_et_les_appels()
    {
        var (reservation, reference, guest, client) = NewReservation();

        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));

        var conversation = await BodyAsync(await ConversationAsync(client, reference));
        Assert.True(conversation.GetProperty("canWrite").GetBoolean());
        Assert.Equal("Mariam Koné", await NameSeenByHotelAsync(client, reference));
        Assert.Equal("NO_GUEST_LINE", await CallReasonAsync(client, reference));
    }

    [Fact]
    public async Task La_reference_se_tape_sans_tenir_compte_des_majuscules()
    {
        var (reservation, reference, guest, client) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));

        Assert.Equal(HttpStatusCode.OK, (await ConversationAsync(client, reference.ToLowerInvariant())).StatusCode);
    }

    [Fact]
    public async Task Une_reservation_inconnue_ou_jamais_confirmee_est_introuvable()
    {
        var (reservation, reference, guest, client) = NewReservation();
        var unknown = await ConversationAsync(client, "R-INCONNUE");

        // Refusée sans avoir été confirmée : rien à montrer.
        await _api.PublishAsync("reservation.rejected",
            TestMessages.Ended(reservation, reference, _hotel, guest, Today, Today.AddDays(2)));
        var rejected = await ConversationAsync(client, reference);

        Assert.Equal("STAY_NOT_FOUND", await unknown.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await rejected.ProblemCodeAsync());
    }

    [Fact]
    public async Task La_reservation_d_un_autre_voyageur_est_introuvable_et_non_interdite()
    {
        var (reservation, reference, guest, _) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));
        using var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var conversation = await ConversationAsync(intruder, reference);
        var call = await intruder.GetAsync($"{Prefix}/client/stays/{reference}/call-availability");

        Assert.Equal("STAY_NOT_FOUND", await conversation.ProblemCodeAsync());
        Assert.Equal("STAY_NOT_FOUND", await call.ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_reservation_sans_compte_voyageur_n_ouvre_rien_a_personne()
    {
        // Réservation prise au comptoir : aucun compte, donc aucun voyageur de l'appli.
        var (reservation, reference, _, client) = NewReservation();
        await ConfirmAsync(reservation, reference, guest: null, Today, Today.AddDays(2));

        Assert.Equal(HttpStatusCode.NotFound, (await ConversationAsync(client, reference)).StatusCode);
    }

    [Fact]
    public async Task Sans_nom_dans_la_reservation_la_reception_voit_Voyageur()
    {
        var (reservation, reference, guest, client) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2), name: "   ");

        Assert.Equal("Voyageur", await NameSeenByHotelAsync(client, reference));
    }

    // ------------------------------------------------------------ Ordre des messages

    [Fact]
    public async Task Une_annulation_ferme_l_envoi_mais_garde_la_conversation_lisible()
    {
        var (reservation, reference, guest, client) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));

        await _api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(reservation, reference, _hotel, guest));

        Assert.False((await BodyAsync(await ConversationAsync(client, reference))).GetProperty("canWrite").GetBoolean());
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
    }

    [Fact]
    public async Task Une_annulation_arrivee_avant_la_confirmation_n_est_pas_defaite_par_elle()
    {
        var (reservation, reference, guest, client) = NewReservation();

        await _api.PublishAsync("reservation.cancelled", TestMessages.Cancelled(reservation, reference, _hotel, guest));
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));

        Assert.False((await BodyAsync(await ConversationAsync(client, reference))).GetProperty("canWrite").GetBoolean());
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
    }

    [Fact]
    public async Task Une_ancienne_confirmation_livree_en_retard_ne_remplace_pas_la_plus_recente()
    {
        var (reservation, reference, guest, client) = NewReservation();
        var now = _api.Clock.GetUtcNow();
        // Dates changées : la confirmation récente dit « aujourd'hui ».
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2), occurredAt: now);

        // L'ancienne (arrivée dans 20 jours) arrive après coup : ignorée.
        await ConfirmAsync(reservation, reference, guest, Today.AddDays(20), Today.AddDays(22), occurredAt: now.AddHours(-1));

        Assert.Equal("NO_GUEST_LINE", await CallReasonAsync(client, reference));
    }

    [Fact]
    public async Task Le_depart_est_definitif_meme_si_l_arrivee_est_livree_apres()
    {
        var (reservation, reference, guest, client) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));

        await _api.PublishAsync("stay.checked_out", TestMessages.CheckedOut(reservation, reference, _hotel, guest, at: _api.Clock.GetUtcNow()));
        await _api.PublishAsync("stay.checked_in", TestMessages.CheckedIn(reservation, reference, _hotel, guest, Today.AddDays(2), "204"));

        // Reparti : plus d'appel, et le voyageur ne peut plus écrire à l'hôtel
        // (la conversation reste lisible ; l'hôtel peut encore lui écrire, voir StayDepartureTests).
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
        Assert.False((await BodyAsync(await ConversationAsync(client, reference))).GetProperty("canWrite").GetBoolean());
    }

    [Fact]
    public async Task Une_arrivee_recue_avant_la_confirmation_suffit_a_ouvrir_le_sejour()
    {
        // L'arrivée implique la confirmation : le voyageur n'attend pas le message en retard.
        var (reservation, reference, guest, client) = NewReservation();

        await _api.PublishAsync("stay.checked_in", TestMessages.CheckedIn(reservation, reference, _hotel, guest, Today.AddDays(2), "204"));

        Assert.Equal("NO_GUEST_LINE", await CallReasonAsync(client, reference));
    }

    [Fact]
    public async Task Le_meme_message_livre_deux_fois_n_est_traite_qu_une_fois()
    {
        var (reservation, reference, guest, _) = NewReservation();
        var envelope = TestMessages.Envelope("reservation.confirmed",
            TestMessages.Confirmed(reservation, reference, _hotel, guest, Today, Today.AddDays(2)));

        Assert.Equal(MessageOutcome.Processed, await _api.PublishAsync(envelope));
        Assert.Equal(MessageOutcome.Duplicate, await _api.PublishAsync(envelope));
    }

    // ------------------------------------------------------------ Messages faux : file d'erreur

    [Fact]
    public async Task Une_reservation_ne_change_jamais_d_hotel_par_message()
    {
        var (reservation, reference, guest, client) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));

        // Sinon la conversation (et ses messages) passerait à un autre hôtel.
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("reservation.confirmed",
            TestMessages.Confirmed(reservation, reference, Guid.NewGuid(), guest, Today, Today.AddDays(2))));
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.checked_in",
            TestMessages.CheckedIn(reservation, "R-AUTRE", _hotel, guest, Today.AddDays(2), "204")));

        Assert.Equal(HttpStatusCode.OK, (await ConversationAsync(client, reference)).StatusCode);
    }

    [Fact]
    public async Task Une_autre_reservation_ne_reprend_pas_une_reference_deja_portee()
    {
        var (reservation, reference, guest, client) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(2));
        var thief = Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidMessageException>(() =>
            ConfirmAsync(Guid.NewGuid(), reference.ToLowerInvariant(), thief, Today, Today.AddDays(2)));

        using var thiefClient = _api.ClientFor(TestTokens.Client(thief.ToString()));
        Assert.Equal(HttpStatusCode.NotFound, (await ConversationAsync(thiefClient, reference)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ConversationAsync(client, reference)).StatusCode);
    }

    [Fact]
    public async Task Un_contenu_incoherent_part_en_file_d_erreur_sans_rien_ecrire()
    {
        var (reservation, reference, guest, client) = NewReservation();

        // Départ avant l'arrivée, identifiants vides, référence hors format, chambres vides.
        await Assert.ThrowsAsync<InvalidMessageException>(() => ConfirmAsync(reservation, reference, guest, Today, Today.AddDays(-1)));
        await Assert.ThrowsAsync<InvalidMessageException>(() => ConfirmAsync(Guid.Empty, reference, guest, Today, Today));
        await Assert.ThrowsAsync<InvalidMessageException>(() => ConfirmAsync(reservation, reference, Guid.Empty, Today, Today));
        await Assert.ThrowsAsync<InvalidMessageException>(() => ConfirmAsync(reservation, "R 1/../x", guest, Today, Today));
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.checked_in",
            TestMessages.CheckedIn(reservation, reference, _hotel, guest, Today.AddDays(2))));
        // Champ du contrat absent : tous les champs sont toujours envoyés.
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("reservation.confirmed",
            new { reservationId = reservation, reference, establishmentId = _hotel, clientSubject = guest }));

        Assert.Equal(HttpStatusCode.NotFound, (await ConversationAsync(client, reference)).StatusCode);
    }

    [Fact]
    public async Task Une_arrivee_qui_partirait_avant_la_date_d_arrivee_connue_est_refusee()
    {
        // Laissée à la contrainte de la base, elle serait prise pour une panne
        // et rejouée sans fin ; refusée ici, elle part en file d'erreur.
        var (reservation, reference, guest, _) = NewReservation();
        await ConfirmAsync(reservation, reference, guest, Today.AddDays(5), Today.AddDays(7));

        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.checked_in",
            TestMessages.CheckedIn(reservation, reference, _hotel, guest, Today.AddDays(1), "204")));
    }
}
