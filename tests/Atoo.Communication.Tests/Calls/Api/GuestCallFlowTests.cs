using System.Net;
using System.Net.Http.Json;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Calls.Api;

/// <summary>
/// Un appel de bout en bout, par l'API, sur une vraie base : le voyageur
/// appelle, les bons postes sonnent, un employé décroche, on raccroche.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class GuestCallFlowTests : IDisposable
{
    private const string Prefix = CallEndpoints.Prefix;

    private readonly CallsApi _api;
    private readonly HotelScenario _hotel;

    public GuestCallFlowTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _hotel = new HotelScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    [Fact]
    public async Task Seuls_les_membres_de_la_ligne_qui_sont_de_service_sonnent()
    {
        var (awa, brice, chef) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa, brice]);
        await _hotel.CreateLineAsync("Cuisine", isGuestEntry: false, [chef]);
        await _hotel.OnDutyAsync(awa);   // membre, de service      → sonne
        await _hotel.OnDutyAsync(chef);  // de service, autre ligne → ne sonne pas
        // Brice : membre, pas de service → ne sonne pas.

        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var started = await response.ReadAsync<StartedCallView>();
        Assert.Equal(CallStatus.Ringing, started.Call.Status);
        var ring = Assert.Single(_api.Notifier.For(started.Call.Id, CallEvents.Ringing));
        Assert.Equal([awa], ring.Employees);
        Assert.Equal("Réception", ring.LineName);
    }

    [Fact]
    public async Task Le_voyageur_recoit_un_acces_voix_pour_CET_appel_seulement()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var started = await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>();

        Assert.Equal(CommunicationApiFactory.LiveKitUrl, started.Media.Url);
        Assert.Equal(started.Call.Id.ToString(), started.Media.Room);
        Assert.False(string.IsNullOrEmpty(started.Media.Token));
    }

    [Fact]
    public async Task Le_premier_qui_decroche_prend_l_appel_les_autres_postes_se_taisent()
    {
        var (awa, brice) = (Guid.NewGuid(), Guid.NewGuid());
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa, brice]);
        await _hotel.OnDutyAsync(awa);
        await _hotel.OnDutyAsync(brice);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        var call = (await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>()).Call;

        using var awaClient = _hotel.Staff(awa);
        using var briceClient = _hotel.Staff(brice);
        var answered = await awaClient.PostAsync($"{Prefix}/hotel/calls/{call.Id}/answer", null);
        var late = await briceClient.PostAsync($"{Prefix}/hotel/calls/{call.Id}/answer", null);

        Assert.Equal(HttpStatusCode.OK, answered.StatusCode);
        var view = await answered.ReadAsync<AnsweredCallView>();
        Assert.Equal(awa, view.Call.AnsweredBy);
        Assert.Equal(call.Id.ToString(), view.Media.Room);

        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("CALL_ALREADY_ANSWERED", await late.ProblemCodeAsync());

        Assert.Equal([brice], Assert.Single(_api.Notifier.For(call.Id, CallEvents.StopRinging)).Employees);
        Assert.Single(_api.Notifier.For(call.Id, CallEvents.Answered));
    }

    [Fact]
    public async Task Le_voyageur_raccroche_l_appel_est_termine_des_deux_cotes()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        var call = (await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>()).Call;
        using var awaClient = _hotel.Staff(awa);
        await awaClient.PostAsync($"{Prefix}/hotel/calls/{call.Id}/answer", null);

        var hangUp = await guest.PostAsync($"{Prefix}/client/calls/{call.Id}/hangup", null);

        Assert.Equal(HttpStatusCode.OK, hangUp.StatusCode);
        Assert.Equal(CallStatus.Ended, (await hangUp.ReadAsync<GuestCallView>()).Status);
        Assert.Single(_api.Notifier.For(call.Id, CallEvents.Ended));
    }

    [Fact]
    public async Task Raccrocher_pendant_la_sonnerie_annule_et_fait_taire_les_postes()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        var call = (await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>()).Call;

        var hangUp = await guest.PostAsync($"{Prefix}/client/calls/{call.Id}/hangup", null);

        Assert.Equal(CallStatus.Cancelled, (await hangUp.ReadAsync<GuestCallView>()).Status);
        Assert.Equal([awa], Assert.Single(_api.Notifier.For(call.Id, CallEvents.StopRinging)).Employees);
    }

    [Fact]
    public async Task Personne_de_service_l_application_propose_un_message()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [Guid.NewGuid()]);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var availability = await (await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability")).ReadAsync<AvailabilityView>();
        var start = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.False(availability.Available);
        Assert.Equal("NO_ONE_ON_DUTY", availability.Reason);
        Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
        Assert.Equal("NO_ONE_ON_DUTY", await start.ProblemCodeAsync());
    }

    [Fact]
    public async Task Personne_de_service_l_appel_est_garde_comme_manque_pour_la_reception()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var start = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        // Le voyageur reçoit la même réponse qu'avant…
        Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
        Assert.Equal("NO_ONE_ON_DUTY", await start.ProblemCodeAsync());
        // … et la réception le retrouve dans les appels manqués en ouvrant Business.
        using var awaClient = _hotel.Staff(awa);
        var missed = await (await awaClient.GetAsync($"{Prefix}/hotel/calls?status=Missed")).ReadAsync<List<HotelCallView>>();
        var call = Assert.Single(missed);
        Assert.Equal(reference, call.ReservationReference);
        Assert.Null(call.AnsweredAt);
        Assert.Equal([awa], Assert.Single(_api.Notifier.For(call.Id, CallEvents.Missed)).Employees);
        // … et la réception reçoit un push « appel manqué » (outbox → service Notification).
        using (var scope = _api.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CommunicationDbContext>();
            var push = Assert.Single(db.Outbox.Where(m => m.CorrelationId == call.Id.ToString()).ToList());
            Assert.Contains("\"MISSED_CALL\"", push.Payload);
        }
        // Rien ne sonne, et rien ne reste « en cours » : le voyageur peut rappeler plus tard.
        Assert.DoesNotContain(_api.Notifier.All, s => s.Event == CallEvents.Ringing);
        await _hotel.OnDutyAsync(awa);
        var again = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
    }

    [Fact]
    public async Task L_appel_manque_sans_personne_de_service_reste_invisible_pour_un_autre_hotel()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [Guid.NewGuid()]);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        using var stranger = new HotelScenario(_api).Staff(Guid.NewGuid());
        var list = await (await stranger.GetAsync($"{Prefix}/hotel/calls")).ReadAsync<List<HotelCallView>>();

        Assert.Empty(list);
    }

    [Fact]
    public async Task Disponible_quand_quelqu_un_est_de_service()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var availability = await (await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability")).ReadAsync<AvailabilityView>();

        Assert.True(availability.Available);
        Assert.Null(availability.Reason);
        // Vérifier ne lance rien : aucun poste n'a sonné.
        Assert.DoesNotContain(_api.Notifier.All, s => s.Event == CallEvents.Ringing && s.Employees.Contains(awa));
    }

    [Fact]
    public async Task Un_seul_appel_a_la_fois_par_sejour()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);
        var second = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("CALL_IN_PROGRESS", await second.ProblemCodeAsync());
    }

    [Fact]
    public async Task Plus_de_5_appels_en_10_minutes_sont_refuses()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        for (var i = 0; i < CallLimits.MaxAttemptsPerWindow; i++)
        {
            var call = (await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>()).Call;
            await guest.PostAsync($"{Prefix}/client/calls/{call.Id}/hangup", null);
        }
        var tooMany = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, tooMany.StatusCode);
        Assert.Equal("TOO_MANY_CALLS", await tooMany.ProblemCodeAsync());
    }

    [Fact]
    public async Task Trop_tot_avant_l_arrivee_on_ne_peut_pas_appeler()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow(), arrivalInDays: 10);

        var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("OUTSIDE_CONTACT_WINDOW", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task L_hotel_sans_ligne_d_entree_ne_prend_pas_encore_les_appels()
    {
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var availability = await (await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability")).ReadAsync<AvailabilityView>();

        Assert.Equal("NO_GUEST_LINE", availability.Reason);
    }
}
