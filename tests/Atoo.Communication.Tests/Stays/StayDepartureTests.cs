using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Atoo.Communication.Api.Events;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Stays;

/// <summary>
/// Fin du séjour côté voyageur : <c>stay.departure_passed</c>,
/// <c>stay.checked_out</c> et <c>stay.extended</c> (file
/// <c>communication.reservation-events</c>). Une fois l'heure de départ
/// passée, le voyageur ne peut plus appeler l'hôtel ni lui écrire ; ses
/// messages restent lisibles et l'hôtel peut encore lui écrire (objet
/// oublié). Une prolongation rouvre jusqu'à la nouvelle heure de départ.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class StayDepartureTests(PostgresFixture database) : IDisposable
{
    private const string Prefix = "/api/v1/communication";

    private readonly CallsApi _api = new(database);
    private readonly Guid _hotel = Guid.NewGuid();

    public void Dispose() => _api.Dispose();

    private DateTimeOffset Now => _api.Clock.GetUtcNow();
    private DateOnly Today => DateOnly.FromDateTime(Now.UtcDateTime);

    /// <summary>Un séjour en cours (arrivé avant-hier, départ aujourd'hui), son voyageur et son appli.</summary>
    private async Task<(Guid Reservation, string Reference, Guid Guest, HttpClient Client)> StayInProgressAsync()
    {
        var guest = Guid.NewGuid();
        var reservation = Guid.NewGuid();
        var reference = $"R-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        await _api.PublishAsync("reservation.confirmed",
            TestMessages.Confirmed(reservation, reference, _hotel, guest, Today.AddDays(-2), Today));
        return (reservation, reference, guest, _api.ClientFor(TestTokens.Client(guest.ToString())));
    }

    private Task<MessageOutcome> DeparturePassedAsync(Guid reservation, string reference, Guid guest, DateTimeOffset departureAt) =>
        _api.PublishAsync("stay.departure_passed", TestMessages.DeparturePassed(reservation, reference, _hotel, guest, departureAt));

    private Task<MessageOutcome> ExtendAsync(Guid reservation, string reference, Guid guest, DateOnly checkOut, DateTimeOffset departureAt) =>
        _api.PublishAsync("stay.extended", TestMessages.Extended(reservation, reference, _hotel, guest, checkOut, departureAt));

    /// <summary>Le voyageur ouvre la conversation de son séjour (créée au besoin) : son identifiant.</summary>
    private static async Task<Guid> OpenAsync(HttpClient guest, string reference)
    {
        var response = await guest.GetAsync($"{Prefix}/client/stays/{reference}/conversation");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>
    /// La conversation telle qu'elle est enregistrée, SANS la rafraîchir
    /// (lien d'une notification) : elle doit déjà suivre les messages reçus.
    /// </summary>
    private static async Task<bool> CanWriteAsync(HttpClient client, string side, Guid conversation)
    {
        var response = await client.GetAsync($"{Prefix}/{side}/conversations/{conversation}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("canWrite").GetBoolean();
    }

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string side, Guid conversation, string text) =>
        client.PostAsJsonAsync($"{Prefix}/{side}/conversations/{conversation}/messages", new { clientMessageId = Guid.NewGuid(), text });

    private static async Task<List<string>> TextsAsync(HttpClient client, string side, Guid conversation)
    {
        var response = await client.GetAsync($"{Prefix}/{side}/conversations/{conversation}/messages");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await BodyAsync(response)).GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!)];
    }

    /// <summary>Un réceptionniste de l'hôtel du séjour.</summary>
    private HttpClient Staff() =>
        _api.ClientFor(TestTokens.Employee(_hotel.ToString(), ["messages.reply"], subject: Guid.NewGuid().ToString()));

    /// <summary>« NO_GUEST_LINE » : plage d'appel ouverte (l'hôtel n'a pas de ligne). « OUTSIDE_CONTACT_WINDOW » : fermée.</summary>
    private static async Task<string?> CallReasonAsync(HttpClient guest, string reference)
    {
        var response = await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await BodyAsync(response)).GetProperty("reason").GetString();
    }

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    // ------------------------------------------------------------ Heure de départ passée

    [Fact]
    public async Task Apres_l_heure_de_depart_le_voyageur_ne_peut_plus_appeler_ni_ecrire_mais_relit_ses_messages()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        var conversation = await OpenAsync(client, reference);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(client, "client", conversation, "Un taxi à 11 h ?")).StatusCode);
        Assert.Equal("NO_GUEST_LINE", await CallReasonAsync(client, reference));

        // Le jour de départ n'est pas fini, mais l'heure de départ est passée.
        Assert.Equal(MessageOutcome.Processed, await DeparturePassedAsync(reservation, reference, guest, Now.AddMinutes(-1)));

        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
        Assert.False(await CanWriteAsync(client, "client", conversation));
        var refused = await PostAsync(client, "client", conversation, "Encore une question");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("CONVERSATION_CLOSED", await refused.ProblemCodeAsync());
        Assert.Equal("Un taxi à 11 h ?", Assert.Single(await TextsAsync(client, "client", conversation)));
    }

    [Fact]
    public async Task Apres_le_depart_l_hotel_peut_encore_ecrire_au_voyageur()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        var conversation = await OpenAsync(client, reference);
        await DeparturePassedAsync(reservation, reference, guest, Now.AddMinutes(-1));
        using var staff = Staff();

        // Objet oublié, facture : dans la limite des 7 jours après le départ.
        Assert.True(await CanWriteAsync(staff, "hotel", conversation));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(staff, "hotel", conversation, "Vous avez oublié un chargeur.")).StatusCode);
        Assert.Equal("Vous avez oublié un chargeur.", Assert.Single(await TextsAsync(client, "client", conversation)));
        Assert.False(await CanWriteAsync(client, "client", conversation));
    }

    [Fact]
    public async Task Le_depart_enregistre_ferme_aussi_l_envoi_au_voyageur_mais_pas_a_l_hotel()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        var conversation = await OpenAsync(client, reference);

        await _api.PublishAsync("stay.checked_out", TestMessages.CheckedOut(reservation, reference, _hotel, guest, at: Now));

        using var staff = Staff();
        Assert.False(await CanWriteAsync(client, "client", conversation));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(client, "client", conversation, "Merci !")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(staff, "hotel", conversation, "Bon retour.")).StatusCode);
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
    }

    // ------------------------------------------------------------ Prolongation

    [Fact]
    public async Task Une_prolongation_rouvre_appels_et_messages_jusqu_a_la_nouvelle_heure()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        var conversation = await OpenAsync(client, reference);
        await DeparturePassedAsync(reservation, reference, guest, Now.AddMinutes(-1));

        // Une nuit de plus : départ demain à la même heure.
        var newDeparture = Now.AddDays(1);
        await ExtendAsync(reservation, reference, guest, Today.AddDays(1), newDeparture);

        Assert.Equal("NO_GUEST_LINE", await CallReasonAsync(client, reference));
        Assert.True(await CanWriteAsync(client, "client", conversation));
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(client, "client", conversation, "Merci pour la nuit de plus")).StatusCode);

        // La nouvelle heure passée, tout se referme, même avant le prochain message d'Hébergement.
        _api.Clock.SetUtcNow(newDeparture);
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(client, "client", conversation, "Trop tard")).StatusCode);
    }

    [Fact]
    public async Task Un_depart_tardif_rouvre_le_meme_jour()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        await DeparturePassedAsync(reservation, reference, guest, Now.AddMinutes(-1));

        await _api.PublishAsync("stay.extended",
            TestMessages.Extended(reservation, reference, _hotel, guest, Today, Now.AddHours(2), addedNights: 0));

        Assert.Equal("NO_GUEST_LINE", await CallReasonAsync(client, reference));
    }

    [Fact]
    public async Task Un_depart_passe_livre_apres_la_prolongation_est_ignore()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        var conversation = await OpenAsync(client, reference);
        var oldDeparture = Now.AddMinutes(-1);
        var newDeparture = Now.AddDays(1);

        // RabbitMQ a livré la prolongation avant l'ancien « départ passé ».
        await ExtendAsync(reservation, reference, guest, Today.AddDays(1), newDeparture);
        await DeparturePassedAsync(reservation, reference, guest, oldDeparture);

        Assert.Equal("NO_GUEST_LINE", await CallReasonAsync(client, reference));
        Assert.True(await CanWriteAsync(client, "client", conversation));

        // Le « départ passé » de la nouvelle heure, lui, ferme.
        _api.Clock.SetUtcNow(newDeparture.AddMinutes(1));
        await DeparturePassedAsync(reservation, reference, guest, newDeparture);
        Assert.False(await CanWriteAsync(client, "client", conversation));
    }

    [Fact]
    public async Task Un_voyageur_reparti_n_est_jamais_rouvert_par_une_prolongation()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        var conversation = await OpenAsync(client, reference);
        await _api.PublishAsync("stay.checked_out", TestMessages.CheckedOut(reservation, reference, _hotel, guest, at: Now));

        Assert.Equal(MessageOutcome.Processed, await ExtendAsync(reservation, reference, guest, Today.AddDays(1), Now.AddDays(1)));

        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
        Assert.False(await CanWriteAsync(client, "client", conversation));
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(client, "client", conversation, "Je reviens ?")).StatusCode);
    }

    // ------------------------------------------------------------ Messages inconnus, renvois, messages faux

    [Fact]
    public async Task Une_reservation_inconnue_est_ignoree_sans_creer_de_sejour()
    {
        var guest = Guid.NewGuid();
        var reservation = Guid.NewGuid();
        var reference = $"R-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        using var client = _api.ClientFor(TestTokens.Client(guest.ToString()));

        Assert.Equal(MessageOutcome.Processed, await DeparturePassedAsync(reservation, reference, guest, Now.AddMinutes(-1)));
        Assert.Equal(MessageOutcome.Processed, await ExtendAsync(reservation, reference, guest, Today.AddDays(1), Now.AddDays(1)));

        var response = await client.GetAsync($"{Prefix}/client/stays/{reference}/conversation");
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Les_renvois_ne_sont_traites_qu_une_fois()
    {
        var (reservation, reference, guest, _) = await StayInProgressAsync();
        var passed = TestMessages.Envelope("stay.departure_passed",
            TestMessages.DeparturePassed(reservation, reference, _hotel, guest, Now.AddMinutes(-1)));
        var extended = TestMessages.Envelope("stay.extended",
            TestMessages.Extended(reservation, reference, _hotel, guest, Today.AddDays(1), Now.AddDays(1)));

        Assert.Equal(MessageOutcome.Processed, await _api.PublishAsync(passed));
        Assert.Equal(MessageOutcome.Duplicate, await _api.PublishAsync(passed));
        Assert.Equal(MessageOutcome.Processed, await _api.PublishAsync(extended));
        Assert.Equal(MessageOutcome.Duplicate, await _api.PublishAsync(extended));
    }

    [Fact]
    public async Task Un_autre_voyageur_ne_profite_pas_du_sejour_rouvert()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        var conversation = await OpenAsync(client, reference);
        await ExtendAsync(reservation, reference, guest, Today.AddDays(1), Now.AddDays(1));
        using var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var call = await intruder.GetAsync($"{Prefix}/client/stays/{reference}/call-availability");
        var post = await PostAsync(intruder, "client", conversation, "Je suis la chambre 204");
        var read = await intruder.GetAsync($"{Prefix}/client/conversations/{conversation}/messages");

        Assert.Equal("STAY_NOT_FOUND", await call.ProblemCodeAsync());
        Assert.Equal("CONVERSATION_NOT_FOUND", await post.ProblemCodeAsync());
        Assert.Equal("CONVERSATION_NOT_FOUND", await read.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_message_incoherent_part_en_file_d_erreur_sans_rien_rouvrir()
    {
        var (reservation, reference, guest, client) = await StayInProgressAsync();
        await DeparturePassedAsync(reservation, reference, guest, Now.AddMinutes(-1));

        // Autre hôtel, autre référence, compte vide, départ avant l'arrivée, champ absent.
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.extended",
            TestMessages.Extended(reservation, reference, Guid.NewGuid(), guest, Today.AddDays(1), Now.AddDays(1))));
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.extended",
            TestMessages.Extended(reservation, "R-AUTRE", _hotel, guest, Today.AddDays(1), Now.AddDays(1))));
        await Assert.ThrowsAsync<InvalidMessageException>(() => ExtendAsync(reservation, reference, Guid.Empty, Today.AddDays(1), Now.AddDays(1)));
        await Assert.ThrowsAsync<InvalidMessageException>(() => ExtendAsync(reservation, reference, guest, Today.AddDays(-5), Now.AddDays(1)));
        await Assert.ThrowsAsync<InvalidMessageException>(() => _api.PublishAsync("stay.extended",
            new { reservationId = reservation, reference, establishmentId = _hotel, clientSubject = guest, checkOut = "2026-12-14" }));

        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await CallReasonAsync(client, reference));
    }
}
