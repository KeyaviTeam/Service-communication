using System.Net;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Api.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Calls.Api;

/// <summary>
/// Ce qui arrive avec le temps, sans que personne n'agisse : bascule vers la
/// ligne de secours, appel manqué, rappel, service qui s'éteint, appel trop long.
/// L'horloge est avancée à la main, le minuteur déclenché à la main.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class RingingTimeTests : IDisposable
{
    private const string Prefix = CallEndpoints.Prefix;

    private readonly CallsApi _api;
    private readonly HotelScenario _hotel;

    public RingingTimeTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _hotel = new HotelScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    private async Task<(Guid CallId, HttpClient Guest)> CallAsync()
    {
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await response.ReadAsync<StartedCallView>()).Call.Id, guest);
    }

    /// <summary>Réception (Awa, 20 s) → secours Gouvernante (Chef, 15 s).</summary>
    private async Task<(Guid Awa, Guid Chef)> ReceptionWithBackupAsync(bool awaOnDuty = true)
    {
        var (awa, chef) = (Guid.NewGuid(), Guid.NewGuid());
        var backup = await _hotel.CreateLineAsync("Gouvernante", isGuestEntry: false, [chef], ringTimeoutSeconds: 15);
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa], ringTimeoutSeconds: 20, backupLineId: backup.Id);
        if (awaOnDuty)
        {
            await _hotel.OnDutyAsync(awa);
        }
        await _hotel.OnDutyAsync(chef);
        return (awa, chef);
    }

    [Fact]
    public async Task Avant_le_delai_rien_ne_bouge()
    {
        await ReceptionWithBackupAsync();
        var (callId, _) = await CallAsync();

        _api.Clock.Advance(TimeSpan.FromSeconds(19));
        await _api.RunTimersAsync();

        Assert.Single(_api.Notifier.For(callId, CallEvents.Ringing));
    }

    [Fact]
    public async Task Sans_reponse_la_ligne_de_secours_sonne_puis_l_appel_est_manque()
    {
        var (awa, chef) = await ReceptionWithBackupAsync();
        var (callId, guest) = await CallAsync();

        _api.Clock.Advance(TimeSpan.FromSeconds(20));
        await _api.RunTimersAsync();

        var escalation = _api.Notifier.For(callId, CallEvents.Ringing).Last();
        Assert.Equal([chef], escalation.Employees);
        Assert.Equal("Gouvernante", escalation.LineName);

        _api.Clock.Advance(TimeSpan.FromSeconds(15));
        await _api.RunTimersAsync();

        var call = await (await guest.GetAsync($"{Prefix}/client/calls/{callId}")).ReadAsync<GuestCallView>();
        Assert.Equal(CallStatus.Missed, call.Status);
        // Tous ceux qui sonnaient se taisent ; le rappel revient à la ligne appelée.
        Assert.Equal(new[] { awa, chef }.Order(), Assert.Single(_api.Notifier.For(callId, CallEvents.StopRinging)).Employees.Order());
        Assert.Equal([awa], Assert.Single(_api.Notifier.For(callId, CallEvents.Missed)).Employees);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Ended));
        // Un seul push « appel manqué » pour la réception, enregistré avec l'appel.
        using var scope = _api.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CommunicationDbContext>();
        Assert.Single(db.Outbox.Where(m => m.CorrelationId == callId.ToString()).ToList());
    }

    [Fact]
    public async Task Personne_a_la_reception_la_ligne_de_secours_sonne_tout_de_suite()
    {
        var (_, chef) = await ReceptionWithBackupAsync(awaOnDuty: false);

        var (callId, _) = await CallAsync();

        var ring = Assert.Single(_api.Notifier.For(callId, CallEvents.Ringing));
        Assert.Equal([chef], ring.Employees);
        Assert.Equal("Gouvernante", ring.LineName);
    }

    [Fact]
    public async Task Si_tous_refusent_on_n_attend_pas_la_fin_du_delai()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (callId, _) = await CallAsync();
        using var awaClient = _hotel.Staff(awa);

        var declined = await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/decline", null);

        Assert.Equal(HttpStatusCode.OK, declined.StatusCode);
        Assert.Equal(CallStatus.Missed, (await declined.ReadAsync<HotelCallView>()).Status);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Missed));
    }

    [Fact]
    public async Task Un_seul_membre_prend_le_rappel_puis_le_clot()
    {
        var (awa, brice, outsider) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa, brice]);
        await _hotel.OnDutyAsync(awa);
        var (callId, _) = await CallAsync();
        _api.Clock.Advance(TimeSpan.FromSeconds(25));
        await _api.RunTimersAsync();
        using var awaClient = _hotel.Staff(awa);
        using var briceClient = _hotel.Staff(brice);
        using var outsiderClient = _hotel.Staff(outsider);

        var outsiderClaim = await outsiderClient.PostAsync($"{Prefix}/hotel/calls/{callId}/callback/claim", null);
        var claim = await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/callback/claim", null);
        var secondClaim = await briceClient.PostAsync($"{Prefix}/hotel/calls/{callId}/callback/claim", null);
        var done = await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/callback/done", null);
        var doneAgain = await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/callback/done", null);

        Assert.Equal("NOT_CALL_PARTICIPANT", await outsiderClaim.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.Equal("CALLBACK_ALREADY_CLAIMED", await secondClaim.ProblemCodeAsync());
        Assert.NotNull((await done.ReadAsync<HotelCallView>()).CallbackDoneAt);
        Assert.Equal("CALLBACK_NOT_AVAILABLE", await doneAgain.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_poste_muet_depuis_plus_de_90_secondes_ne_sonne_plus_et_revient_au_signe_de_vie()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using var awaClient = _hotel.Staff(awa);
        var availability = $"{Prefix}/client/stays/{reference}/call-availability";

        // Téléphone éteint, réseau coupé : on ne fait pas sonner dans le vide.
        _api.Clock.Advance(DutySession.HeartbeatTolerance + TimeSpan.FromSeconds(1));
        var silent = await (await guest.GetAsync(availability)).ReadAsync<AvailabilityView>();

        var heartbeat = await awaClient.PostAsync($"{Prefix}/hotel/duty/heartbeat", null);
        var back = await (await guest.GetAsync(availability)).ReadAsync<AvailabilityView>();

        Assert.Equal("NO_ONE_ON_DUTY", silent.Reason);
        Assert.Equal(HttpStatusCode.OK, heartbeat.StatusCode);
        Assert.True(back.Available);
    }

    [Fact]
    public async Task Quitter_son_service_arrete_les_appels_et_le_signe_de_vie()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        using var awaClient = _hotel.Staff(awa);

        var end = await awaClient.DeleteAsync($"{Prefix}/hotel/duty");
        var current = await awaClient.GetAsync($"{Prefix}/hotel/duty");
        var heartbeat = await awaClient.PostAsync($"{Prefix}/hotel/duty/heartbeat", null);

        Assert.Equal(HttpStatusCode.NoContent, end.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
        Assert.Equal("DUTY_NOT_ACTIVE", await heartbeat.ProblemCodeAsync());
    }

    [Fact]
    public async Task Prendre_son_service_sur_un_autre_poste_clot_le_precedent()
    {
        var awa = Guid.NewGuid();
        await _hotel.OnDutyAsync(awa);
        var second = await _hotel.RegisterDeviceAsync("Tablette bar");
        using var awaClient = _hotel.Staff(awa);

        var moved = await HotelScenario.StartDutyAsync(awaClient, second.Device.Id, second.Secret);
        var current = await (await awaClient.GetAsync($"{Prefix}/hotel/duty")).ReadAsync<DutyView>();

        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(second.Device.Id, current.DeviceId);
    }

    [Fact]
    public async Task Un_appel_de_plus_de_30_minutes_est_coupe()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (callId, guest) = await CallAsync();
        using var awaClient = _hotel.Staff(awa);
        await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/answer", null);

        _api.Clock.Advance(GuestCall.MaxDuration);
        await _api.RunTimersAsync();

        var call = await (await guest.GetAsync($"{Prefix}/client/calls/{callId}")).ReadAsync<GuestCallView>();
        Assert.Equal(CallStatus.Ended, call.Status);
        Assert.Equal(CallEndReason.MaxDurationReached, call.EndReason);
        Assert.Single(_api.Notifier.For(callId, CallEvents.Ended));
    }

    [Fact]
    public async Task Un_appel_decroche_n_est_jamais_bascule_ni_manque()
    {
        var (awa, chef) = await ReceptionWithBackupAsync();
        var (callId, guest) = await CallAsync();
        using var awaClient = _hotel.Staff(awa);
        await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/answer", null);

        _api.Clock.Advance(TimeSpan.FromMinutes(1));
        await _api.RunTimersAsync();

        var call = await (await guest.GetAsync($"{Prefix}/client/calls/{callId}")).ReadAsync<GuestCallView>();
        Assert.Equal(CallStatus.Answered, call.Status);
        Assert.DoesNotContain(_api.Notifier.For(callId, CallEvents.Ringing), r => r.Employees.Contains(chef));
    }
}
