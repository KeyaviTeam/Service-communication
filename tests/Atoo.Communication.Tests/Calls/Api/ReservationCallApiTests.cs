using System.Net;
using System.Text.Json;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Persistence;
using Atoo.Communication.Tests.Support;
using Atoo.Communication.Api.Security;
using Microsoft.Extensions.DependencyInjection;

namespace Atoo.Communication.Tests.Calls.Api;

/// <summary>
/// « Appeler » depuis la fiche réservation de Business : la réception appelle
/// le voyageur dans l'appli tant que son séjour est en cours ou à venir
/// (contrat, section 9 bis). Le parcours, puis chaque refus qui protège le
/// voyageur et les autres hôtels.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class ReservationCallApiTests : IDisposable
{
    private const string Prefix = CallEndpoints.Prefix;

    private readonly CallsApi _api;
    private readonly HotelScenario _hotel;

    public ReservationCallApiTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _hotel = new HotelScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    private static Task<HttpResponseMessage> CallAsync(HttpClient staff, string reference) =>
        staff.PostAsync($"{Prefix}/hotel/reservations/{reference}/call", null);

    /// <summary>La ligne Réception (entrée des voyageurs), avec Awa.</summary>
    private async Task<Guid> ReceptionAsync()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        return awa;
    }

    private List<JsonElement> PushesFor(Guid callId)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommunicationDbContext>();
        return [.. db.Outbox.Where(m => m.CorrelationId == callId.ToString()).ToList()
            .Select(m => JsonDocument.Parse(m.Payload).RootElement.GetProperty("data").Clone())];
    }

    [Fact]
    public async Task La_reception_appelle_un_voyageur_en_sejour_qui_decroche()
    {
        var awa = await ReceptionAsync();
        var (guestId, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using var awaClient = _hotel.Staff(awa);

        var started = await CallAsync(awaClient, reference);

        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var placed = await started.ReadAsync<AnsweredCallView>();
        Assert.Equal(CallDirection.HotelToGuest, placed.Call.Direction);
        Assert.Equal(CallStatus.Ringing, placed.Call.Status);
        Assert.Equal(awa, placed.Call.PlacedBy);
        Assert.Null(placed.Call.CallbackOfCallId);
        Assert.Equal("204", placed.Call.RoomNumber);
        Assert.Equal(placed.Call.Id.ToString(), placed.Media.Room);
        var callId = placed.Call.Id;

        // Le téléphone du voyageur sonne : temps réel et push, à SON compte.
        Assert.Single(_api.Notifier.For(callId, CallEvents.Incoming));
        var push = Assert.Single(PushesFor(callId));
        Assert.Equal(guestId.ToString(), push.GetProperty("recipient").GetProperty("subject").GetString());
        Assert.Equal("INCOMING_CALL", push.GetProperty("variables").GetProperty("type").GetString());

        var answered = await guest.PostAsync($"{Prefix}/client/calls/{callId}/answer", null);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        Assert.Equal(CallStatus.Answered, (await answered.ReadAsync<StartedCallView>()).Call.Status);
    }

    [Fact]
    public async Task Une_reservation_confirmee_pour_dans_un_mois_peut_deja_etre_appelee()
    {
        var awa = await ReceptionAsync();
        // Bien avant les 3 jours où le voyageur, lui, peut appeler.
        var (_, reference, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow(), arrivalInDays: 30);
        using var awaClient = _hotel.Staff(awa);

        var started = await CallAsync(awaClient, reference);

        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
    }

    [Fact]
    public async Task Sans_reponse_le_voyageur_recoit_appel_manque()
    {
        var awa = await ReceptionAsync();
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using var awaClient = _hotel.Staff(awa);
        var callId = (await (await CallAsync(awaClient, reference)).ReadAsync<AnsweredCallView>()).Call.Id;

        _api.Clock.Advance(GuestCall.HotelToGuestRingTimeout);
        await _api.RunTimersAsync();

        var call = await (await guest.GetAsync($"{Prefix}/client/calls/{callId}")).ReadAsync<GuestCallView>();
        Assert.Equal(CallStatus.Missed, call.Status);
        Assert.Contains(PushesFor(callId), p => p.GetProperty("variables").GetProperty("type").GetString() == "HOTEL_MISSED_CALL");
    }

    [Fact]
    public async Task La_reservation_d_un_autre_hotel_est_introuvable()
    {
        await ReceptionAsync();
        var (_, reference, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        // Un autre hôtel, avec sa propre ligne : il ne voit pas la réservation.
        var other = new HotelScenario(_api);
        var bintou = Guid.NewGuid();
        await other.CreateLineAsync("Réception", isGuestEntry: true, [bintou]);
        using var bintouClient = other.Staff(bintou);

        var response = await CallAsync(bintouClient, reference);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Une_reference_inconnue_ou_mal_formee_est_introuvable()
    {
        var awa = await ReceptionAsync();
        using var awaClient = _hotel.Staff(awa);

        Assert.Equal("STAY_NOT_FOUND", await (await CallAsync(awaClient, "ATOO-INCONNUE")).ProblemCodeAsync());
        Assert.Equal("STAY_NOT_FOUND", await (await CallAsync(awaClient, "pas%20valide%27--")).ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_client_sans_compte_Atoo_s_appelle_par_le_telephone()
    {
        var awa = await ReceptionAsync();
        var reference = $"ATOO-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var today = DateOnly.FromDateTime(_api.Clock.GetUtcNow().UtcDateTime);
        // Réservation au comptoir : aucun compte voyageur.
        await _api.PublishAsync("reservation.confirmed",
            TestMessages.Confirmed(Guid.NewGuid(), reference, _hotel.HotelId, guest: null, today, today.AddDays(2)));
        using var awaClient = _hotel.Staff(awa);

        var response = await CallAsync(awaClient, reference);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("GUEST_WITHOUT_APP", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Apres_le_depart_ou_une_annulation_on_n_appelle_plus()
    {
        var awa = await ReceptionAsync();
        using var awaClient = _hotel.Staff(awa);

        var (guestId, leftRef, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        await _api.PublishAsync("stay.checked_out",
            TestMessages.CheckedOut(_hotel.LastReservationId, leftRef, _hotel.HotelId, guestId));
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await (await CallAsync(awaClient, leftRef)).ProblemCodeAsync());

        var (otherGuest, cancelledRef, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow(), arrivalInDays: 10);
        await _api.PublishAsync("reservation.cancelled",
            TestMessages.Cancelled(_hotel.LastReservationId, cancelledRef, _hotel.HotelId, otherGuest));
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await (await CallAsync(awaClient, cancelledRef)).ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_lendemain_du_depart_prevu_on_n_appelle_plus()
    {
        var awa = await ReceptionAsync();
        using var awaClient = _hotel.Staff(awa);
        // Arrivée dans 2 jours, départ 2 jours après : fini 5 jours plus tard.
        var (_, reference, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow(), arrivalInDays: 2);

        _api.Clock.Advance(TimeSpan.FromDays(5));

        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await (await CallAsync(awaClient, reference)).ProblemCodeAsync());
    }

    [Fact]
    public async Task Sans_ligne_pour_les_voyageurs_l_hotel_ne_peut_pas_appeler()
    {
        var (_, reference, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using var awaClient = _hotel.Staff(Guid.NewGuid());

        var response = await CallAsync(awaClient, reference);

        Assert.Equal("NO_GUEST_LINE", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Pas_deux_appels_a_la_fois_ni_plus_de_trois_en_dix_minutes()
    {
        var awa = await ReceptionAsync();
        var (_, reference, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using var awaClient = _hotel.Staff(awa);

        var first = await (await CallAsync(awaClient, reference)).ReadAsync<AnsweredCallView>();
        Assert.Equal("CALL_IN_PROGRESS", await (await CallAsync(awaClient, reference)).ProblemCodeAsync());

        await awaClient.PostAsync($"{Prefix}/hotel/calls/{first.Call.Id}/hangup", null);
        for (var i = 0; i < CallLimits.MaxCallbacksPerWindow - 1; i++)
        {
            var again = await (await CallAsync(awaClient, reference)).ReadAsync<AnsweredCallView>();
            await awaClient.PostAsync($"{Prefix}/hotel/calls/{again.Call.Id}/hangup", null);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await CallAsync(awaClient, reference)).StatusCode);
    }

    [Fact]
    public async Task Il_faut_la_permission_de_repondre_aux_appels_et_un_jeton_d_employe()
    {
        await ReceptionAsync();
        var (guestId, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        // Un employé de l'hôtel sans « calls.answer ».
        using var noAnswer = _api.ClientFor(TestTokens.Employee(
            _hotel.HotelId.ToString(), [AtooPermissions.CallsManage], subject: Guid.NewGuid().ToString()));
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(noAnswer, reference)).StatusCode);

        // Le voyageur lui-même ne passe pas par la route de l'hôtel.
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(guest, reference)).StatusCode);

        // Sans jeton.
        using var anonymous = _api.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(anonymous, reference)).StatusCode);
    }
}
