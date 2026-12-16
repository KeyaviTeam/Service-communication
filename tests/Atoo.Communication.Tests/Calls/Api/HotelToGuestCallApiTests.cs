using System.Net;
using System.Text.Json;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Persistence;
using Atoo.Communication.Tests.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Atoo.Communication.Tests.Calls.Api;

/// <summary>
/// « Appeler dans l'appli » : la réception rappelle le voyageur d'un appel
/// manqué (contrat, section 9). Parcours complet par HTTP, et les refus qui
/// protègent le voyageur et les autres hôtels.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class HotelToGuestCallApiTests : IDisposable
{
    private const string Prefix = CallEndpoints.Prefix;

    private readonly CallsApi _api;
    private readonly HotelScenario _hotel;

    public HotelToGuestCallApiTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _hotel = new HotelScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    /// <summary>Awa et Brice sur la ligne Réception, personne de service : l'appel du voyageur est manqué.</summary>
    private async Task<(Guid Awa, Guid Brice, Guid MissedId, Guid GuestId, HttpClient Guest)> MissedCallAsync(int arrivalInDays = 0)
    {
        var (awa, brice) = (Guid.NewGuid(), Guid.NewGuid());
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa, brice]);
        var (guestId, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow(), arrivalInDays);
        var refused = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);
        Assert.Equal("NO_ONE_ON_DUTY", await refused.ProblemCodeAsync());
        var missed = Assert.Single(await (await guest.GetAsync($"{Prefix}/client/stays/{reference}/calls")).ReadAsync<List<GuestCallView>>());
        return (awa, brice, missed.Id, guestId, guest);
    }

    private static Task<HttpResponseMessage> CallBackAsync(HttpClient staff, Guid missedId) =>
        staff.PostAsync($"{Prefix}/hotel/calls/{missedId}/callback/call", null);

    private List<JsonElement> PushesFor(Guid callId)
    {
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommunicationDbContext>();
        return [.. db.Outbox.Where(m => m.CorrelationId == callId.ToString()).ToList()
            .Select(m => JsonDocument.Parse(m.Payload).RootElement.GetProperty("data").Clone())];
    }

    private static string? Type(JsonElement push) => push.GetProperty("variables").GetProperty("type").GetString();

    [Fact]
    public async Task La_reception_rappelle_le_voyageur_qui_decroche_puis_raccroche()
    {
        var (awa, _, missedId, guestId, guest) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);

        var started = await CallBackAsync(awaClient, missedId);

        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var placed = await started.ReadAsync<AnsweredCallView>();
        Assert.Equal(CallDirection.HotelToGuest, placed.Call.Direction);
        Assert.Equal(CallStatus.Ringing, placed.Call.Status);
        Assert.Equal(awa, placed.Call.PlacedBy);
        Assert.Equal(missedId, placed.Call.CallbackOfCallId);
        Assert.Equal(placed.Call.Id.ToString(), placed.Media.Room);
        var callId = placed.Call.Id;

        // Le téléphone du voyageur sonne : temps réel si l'appli est ouverte, push sinon.
        Assert.Single(_api.Notifier.For(callId, CallEvents.Incoming));
        var push = Assert.Single(PushesFor(callId));
        Assert.Equal(guestId.ToString(), push.GetProperty("recipient").GetProperty("subject").GetString());
        var variables = push.GetProperty("variables");
        Assert.Equal("INCOMING_CALL", variables.GetProperty("type").GetString());
        Assert.Equal(callId.ToString(), variables.GetProperty("callId").GetString());
        Assert.Equal("Hôtel du Plateau", variables.GetProperty("title").GetString());
        Assert.True(variables.TryGetProperty("expiresAt", out _));

        // Le voyageur décroche : il entre dans la même salle, Awa est prévenue.
        _api.Clock.Advance(TimeSpan.FromSeconds(6));
        var answered = await guest.PostAsync($"{Prefix}/client/calls/{callId}/answer", null);
        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        var guestView = await answered.ReadAsync<StartedCallView>();
        Assert.Equal(CallStatus.Answered, guestView.Call.Status);
        Assert.Equal(callId.ToString(), guestView.Media.Room);
        Assert.Equal("Hôtel du Plateau", guestView.Call.HotelName);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Answered));

        // Le délai de sonnerie passé ne coupe pas une conversation.
        _api.Clock.Advance(TimeSpan.FromSeconds(60));
        await _api.RunTimersAsync();

        var hungUp = await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/hangup", null);
        Assert.Equal(CallEndReason.StaffHungUp, (await hungUp.ReadAsync<HotelCallView>()).EndReason);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Ended));

        // L'appel d'origine reste à rappeler, pris par Awa, jusqu'à « Marquer rappelé ».
        var calls = await (await awaClient.GetAsync($"{Prefix}/hotel/calls")).ReadAsync<List<HotelCallView>>();
        var original = Assert.Single(calls, c => c.Id == missedId);
        Assert.Equal(awa, original.CallbackClaimedBy);
        Assert.Null(original.CallbackDoneAt);
    }

    [Fact]
    public async Task Sans_reponse_le_voyageur_recoit_appel_manque_et_l_employe_est_prevenu()
    {
        var (awa, _, missedId, _, guest) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);
        var callId = (await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>()).Call.Id;

        _api.Clock.Advance(GuestCall.HotelToGuestRingTimeout);
        await _api.RunTimersAsync();

        var call = await (await guest.GetAsync($"{Prefix}/client/calls/{callId}")).ReadAsync<GuestCallView>();
        Assert.Equal(CallStatus.Missed, call.Status);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Ended));
        // Pas de « à rappeler » pour la réception : c'est elle qui appelait.
        Assert.Empty(_api.Notifier.For(callId, CallEvents.Missed));
        var pushes = PushesFor(callId);
        Assert.Equal(2, pushes.Count);
        var missedPush = Assert.Single(pushes, p => Type(p) == "HOTEL_MISSED_CALL").GetProperty("variables");
        Assert.Equal("Appel manqué · Hôtel du Plateau", missedPush.GetProperty("title").GetString());

        // Trop tard pour décrocher.
        var late = await guest.PostAsync($"{Prefix}/client/calls/{callId}/answer", null);
        Assert.Equal("CALL_NOT_RINGING", await late.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_voyageur_refuse_sans_recevoir_appel_manque()
    {
        var (awa, _, missedId, _, guest) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);
        var callId = (await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>()).Call.Id;

        var declined = await guest.PostAsync($"{Prefix}/client/calls/{callId}/decline", null);

        Assert.Equal(CallStatus.Missed, (await declined.ReadAsync<GuestCallView>()).Status);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Ended));
        Assert.Single(PushesFor(callId)); // seulement le push qui faisait sonner
    }

    [Fact]
    public async Task L_employe_qui_renonce_fait_taire_le_telephone_du_voyageur()
    {
        var (awa, brice, missedId, _, _) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);
        using var briceClient = _hotel.Staff(brice);
        var callId = (await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>()).Call.Id;

        var byBrice = await briceClient.PostAsync($"{Prefix}/hotel/calls/{callId}/hangup", null);
        var byAwa = await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/hangup", null);

        Assert.Equal("NOT_CALL_PARTICIPANT", await byBrice.ProblemCodeAsync());
        Assert.Equal(CallStatus.Cancelled, (await byAwa.ReadAsync<HotelCallView>()).Status);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Ended));
        Assert.Equal(["CALL_ENDED", "INCOMING_CALL"], PushesFor(callId).Select(Type).Order());
    }

    // ------------------------------------------------------------- Refus

    [Fact]
    public async Task Seul_un_membre_de_la_ligne_appelee_peut_rappeler_et_pas_si_un_collegue_a_pris_le_rappel()
    {
        var (awa, brice, missedId, _, _) = await MissedCallAsync();
        using var outsider = _hotel.Staff(Guid.NewGuid());
        using var awaClient = _hotel.Staff(awa);
        using var briceClient = _hotel.Staff(brice);

        var byOutsider = await CallBackAsync(outsider, missedId);
        await awaClient.PostAsync($"{Prefix}/hotel/calls/{missedId}/callback/claim", null);
        var byBrice = await CallBackAsync(briceClient, missedId);

        Assert.Equal("NOT_CALL_PARTICIPANT", await byOutsider.ProblemCodeAsync());
        Assert.Equal("CALLBACK_ALREADY_CLAIMED", await byBrice.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_autre_hotel_ne_trouve_pas_l_appel()
    {
        var (awa, _, missedId, _, _) = await MissedCallAsync();
        var otherHotel = new HotelScenario(_api);
        using var stranger = otherHotel.Staff(awa);

        var response = await CallBackAsync(stranger, missedId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("CALL_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_autre_voyageur_ne_peut_ni_decrocher_ni_refuser()
    {
        var (awa, _, missedId, _, _) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);
        var callId = (await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>()).Call.Id;
        using var stranger = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var answer = await stranger.PostAsync($"{Prefix}/client/calls/{callId}/answer", null);
        var decline = await stranger.PostAsync($"{Prefix}/client/calls/{callId}/decline", null);

        Assert.Equal("CALL_NOT_FOUND", await answer.ProblemCodeAsync());
        Assert.Equal("CALL_NOT_FOUND", await decline.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_employe_ne_peut_pas_decrocher_par_la_route_du_voyageur()
    {
        var (awa, _, missedId, _, _) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);
        var callId = (await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>()).Call.Id;

        var response = await awaClient.PostAsync($"{Prefix}/client/calls/{callId}/answer", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Pas_deux_appels_a_la_fois_ni_plus_de_trois_rappels_en_dix_minutes()
    {
        var (awa, _, missedId, _, _) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);

        var first = await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>();
        var whileRinging = await CallBackAsync(awaClient, missedId);
        Assert.Equal("CALL_IN_PROGRESS", await whileRinging.ProblemCodeAsync());

        await awaClient.PostAsync($"{Prefix}/hotel/calls/{first.Call.Id}/hangup", null);
        for (var i = 0; i < CallLimits.MaxCallbacksPerWindow - 1; i++)
        {
            var again = await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>();
            await awaClient.PostAsync($"{Prefix}/hotel/calls/{again.Call.Id}/hangup", null);
        }
        var tooMany = await CallBackAsync(awaClient, missedId);

        Assert.Equal(HttpStatusCode.TooManyRequests, tooMany.StatusCode);
    }

    [Fact]
    public async Task Les_rappels_de_l_hotel_ne_retirent_aucun_essai_au_voyageur()
    {
        var (awa, _, missedId, _, guest) = await MissedCallAsync();
        using var awaClient = _hotel.Staff(awa);
        for (var i = 0; i < CallLimits.MaxCallbacksPerWindow; i++)
        {
            var callback = await (await CallBackAsync(awaClient, missedId)).ReadAsync<AnsweredCallView>();
            await guest.PostAsync($"{Prefix}/client/calls/{callback.Call.Id}/decline", null);
        }
        var reference = (await (await guest.GetAsync($"{Prefix}/client/calls/{missedId}")).ReadAsync<GuestCallView>()).ReservationReference;

        var availability = await (await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability")).ReadAsync<AvailabilityView>();

        // Toujours « personne de service », et non « trop d'appels ».
        Assert.Equal("NO_ONE_ON_DUTY", availability.Reason);
    }

    [Fact]
    public async Task Hors_de_la_periode_de_contact_on_ne_rappelle_pas()
    {
        var (awa, _, missedId, _, _) = await MissedCallAsync(arrivalInDays: 2);
        using var awaClient = _hotel.Staff(awa);

        // Départ deux jours après l'arrivée : la période est finie cinq jours plus tard.
        _api.Clock.Advance(TimeSpan.FromDays(5));
        var response = await CallBackAsync(awaClient, missedId);

        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await response.ProblemCodeAsync());
    }
}
