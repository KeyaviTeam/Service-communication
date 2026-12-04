using System.Net;
using System.Net.Http.Json;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Calls.Api;

/// <summary>
/// Qui peut faire quoi. Chaque test tente un accès qui DOIT être refusé :
/// autre hôtel, autre voyageur, mauvaise permission, poste non autorisé.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class CallAccessTests : IDisposable
{
    private const string Prefix = CallEndpoints.Prefix;

    private readonly CallsApi _api;
    private readonly HotelScenario _hotel;
    private readonly HotelScenario _otherHotel;

    public CallAccessTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _hotel = new HotelScenario(_api);
        _otherHotel = new HotelScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    /// <summary>Un appel qui sonne chez Awa, dans <see cref="_hotel"/>.</summary>
    private async Task<(Guid CallId, Guid Awa, HttpClient Guest)> RingingCallAsync()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);
        return ((await response.ReadAsync<StartedCallView>()).Call.Id, awa, guest);
    }

    // ----------------------------------------------------------- Voyageurs

    [Fact]
    public async Task La_reservation_d_un_autre_voyageur_est_introuvable()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        var (_, reference, _) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var response = await intruder.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("STAY_NOT_FOUND", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task L_appel_d_un_autre_voyageur_est_introuvable_et_on_ne_peut_pas_le_raccrocher()
    {
        var (callId, _, _) = await RingingCallAsync();
        using var intruder = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var read = await intruder.GetAsync($"{Prefix}/client/calls/{callId}");
        var hangUp = await intruder.PostAsync($"{Prefix}/client/calls/{callId}/hangup", null);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, hangUp.StatusCode);
        Assert.Equal("CALL_NOT_FOUND", await hangUp.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_voyageur_ne_voit_aucun_identifiant_d_employe()
    {
        var (callId, awa, guest) = await RingingCallAsync();
        using var awaClient = _hotel.Staff(awa);
        await awaClient.PostAsync($"{Prefix}/hotel/calls/{callId}/answer", null);

        var json = await guest.GetStringAsync($"{Prefix}/client/calls/{callId}");

        Assert.DoesNotContain(awa.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("answeredBy", json, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("ab$cd")]
    [InlineData("a%2F..%2Fadmin")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678901234567890")]
    public async Task Une_reference_hors_format_est_refusee_avant_d_aller_plus_loin(string reference)
    {
        using var guest = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_REQUEST", await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_employe_ne_passe_pas_par_les_routes_voyageur_et_inversement()
    {
        using var employee = _hotel.Staff(Guid.NewGuid());
        using var guest = _api.ClientFor(TestTokens.Client(Guid.NewGuid().ToString()));

        Assert.Equal(HttpStatusCode.Forbidden, (await employee.PostAsync($"{Prefix}/client/stays/ATOO-1/calls", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync($"{Prefix}/hotel/calls")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync($"{Prefix}/hotel/lines")).StatusCode);
    }

    [Fact]
    public async Task Sans_jeton_rien_n_est_accessible()
    {
        using var anonymous = _api.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Prefix}/hotel/calls")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"{Prefix}/client/stays/ATOO-1/calls", null)).StatusCode);
    }

    // --------------------------------------------------------- Entre hôtels

    [Fact]
    public async Task Un_employe_d_un_autre_hotel_ne_voit_ni_ne_decroche_l_appel()
    {
        var (callId, _, _) = await RingingCallAsync();
        using var stranger = _otherHotel.Staff(Guid.NewGuid());

        var answer = await stranger.PostAsync($"{Prefix}/hotel/calls/{callId}/answer", null);
        var list = await (await stranger.GetAsync($"{Prefix}/hotel/calls")).ReadAsync<List<HotelCallView>>();

        // 404 et non 403 : on ne lui apprend même pas que l'appel existe.
        Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        Assert.Equal("CALL_NOT_FOUND", await answer.ProblemCodeAsync());
        Assert.DoesNotContain(list, c => c.Id == callId);
    }

    [Fact]
    public async Task Les_lignes_et_les_postes_d_un_autre_hotel_sont_invisibles_et_intouchables()
    {
        var line = await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        var device = await _hotel.RegisterDeviceAsync();
        using var otherManager = _otherHotel.Manager;

        var lines = await (await otherManager.GetAsync($"{Prefix}/hotel/lines")).ReadAsync<List<LineView>>();
        var devices = await (await otherManager.GetAsync($"{Prefix}/hotel/devices")).ReadAsync<List<DeviceView>>();
        var rename = await otherManager.PutAsJsonAsync($"{Prefix}/hotel/lines/{line.Id}", new LineRequest("Piratée", false, 25, null));
        var members = await otherManager.PutAsJsonAsync($"{Prefix}/hotel/lines/{line.Id}/members", new MembersRequest([Guid.NewGuid()]));
        var revoke = await otherManager.DeleteAsync($"{Prefix}/hotel/devices/{device.Device.Id}");

        Assert.Empty(lines);
        Assert.Empty(devices);
        Assert.Equal(HttpStatusCode.NotFound, rename.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, members.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, revoke.StatusCode);
    }

    [Fact]
    public async Task La_ligne_de_secours_doit_etre_du_meme_hotel()
    {
        var foreignLine = await _otherHotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        using var manager = _hotel.Manager;

        var response = await manager.PostAsJsonAsync($"{Prefix}/hotel/lines", new LineRequest("Réception", true, 25, foreignLine.Id));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("LINE_NOT_FOUND", await response.ProblemCodeAsync());
    }

    // ---------------------------------------------------------- Permissions

    [Fact]
    public async Task Un_receptionniste_ne_configure_ni_lignes_ni_postes()
    {
        using var receptionist = _hotel.Staff(Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden,
            (await receptionist.PostAsJsonAsync($"{Prefix}/hotel/lines", new LineRequest("X", true, 25, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await receptionist.PostAsJsonAsync($"{Prefix}/hotel/devices", new DeviceRequest("X"))).StatusCode);
    }

    [Fact]
    public async Task Sans_calls_answer_on_ne_prend_pas_son_service_et_on_ne_decroche_pas()
    {
        var (callId, _, _) = await RingingCallAsync();
        // Un VRAI poste, avec son vrai secret : seul le manque de permission
        // peut expliquer le refus (et pas « poste inconnu »).
        var device = await _hotel.RegisterDeviceAsync();
        using var housekeeper = _api.ClientFor(TestTokens.Employee(
            _hotel.HotelId.ToString(), ["reservations.read"], subject: Guid.NewGuid().ToString()));

        var duty = await HotelScenario.StartDutyAsync(housekeeper, device.Device.Id, device.Secret);
        var answer = await housekeeper.PostAsync($"{Prefix}/hotel/calls/{callId}/answer", null);
        var list = await housekeeper.GetAsync($"{Prefix}/hotel/calls");

        Assert.Equal(HttpStatusCode.Forbidden, duty.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        // Refus d'accès, pas refus métier : aucune règle n'a été évaluée,
        // c'est la permission qui manque.
        Assert.Equal("INSUFFICIENT_PERMISSION", await duty.ProblemCodeAsync());
        Assert.Equal("INSUFFICIENT_PERMISSION", await answer.ProblemCodeAsync());
    }

    [Fact]
    public async Task Un_employe_qui_n_a_pas_sonne_ne_peut_pas_decrocher()
    {
        var (callId, _, _) = await RingingCallAsync();
        var outsider = Guid.NewGuid();
        await _hotel.OnDutyAsync(outsider);
        using var outsiderClient = _hotel.Staff(outsider);

        var response = await outsiderClient.PostAsync($"{Prefix}/hotel/calls/{callId}/answer", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("NOT_A_RING_TARGET", await response.ProblemCodeAsync());
    }

    // ---------------------------------------------------- Postes autorisés

    [Fact]
    public async Task Le_secret_du_poste_n_est_montre_qu_une_fois()
    {
        var device = await _hotel.RegisterDeviceAsync();
        using var manager = _hotel.Manager;

        var listing = await manager.GetStringAsync($"{Prefix}/hotel/devices");

        Assert.Equal(43, device.Secret.Length);
        Assert.DoesNotContain(device.Secret, listing, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", listing, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Prendre_son_service_exige_le_bon_poste_et_le_bon_secret()
    {
        var device = await _hotel.RegisterDeviceAsync();
        var foreignDevice = await _otherHotel.RegisterDeviceAsync();
        using var staff = _hotel.Staff(Guid.NewGuid());

        var attempts = new[]
        {
            await HotelScenario.StartDutyAsync(staff, null, null),
            await HotelScenario.StartDutyAsync(staff, device.Device.Id, null),
            await HotelScenario.StartDutyAsync(staff, device.Device.Id, device.Secret + "x"),
            await HotelScenario.StartDutyAsync(staff, device.Device.Id, foreignDevice.Secret),
            // Le bon couple, mais le poste d'un autre hôtel.
            await HotelScenario.StartDutyAsync(staff, foreignDevice.Device.Id, foreignDevice.Secret),
            await HotelScenario.StartDutyAsync(staff, Guid.NewGuid(), device.Secret),
        };

        foreach (var response in attempts)
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal("DEVICE_NOT_AUTHORIZED", await response.ProblemCodeAsync());
        }
        Assert.Equal(HttpStatusCode.OK, (await HotelScenario.StartDutyAsync(staff, device.Device.Id, device.Secret)).StatusCode);
    }

    [Fact]
    public async Task Revoquer_un_poste_coupe_aussitot_le_service_ouvert_dessus()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        var device = await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using var manager = _hotel.Manager;
        using var awaClient = _hotel.Staff(awa);

        var revoke = await manager.DeleteAsync($"{Prefix}/hotel/devices/{device.Device.Id}");
        var availability = await (await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability")).ReadAsync<AvailabilityView>();
        // Le service lui-même est clos (pas seulement « ne sonne plus ») :
        // Business ne doit pas afficher Awa « de service » sur un poste coupé.
        var current = await awaClient.GetAsync($"{Prefix}/hotel/duty");
        var heartbeat = await awaClient.PostAsync($"{Prefix}/hotel/duty/heartbeat", null);
        var again = await HotelScenario.StartDutyAsync(awaClient, device.Device.Id, device.Secret);

        Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        Assert.NotNull((await revoke.ReadAsync<DeviceView>()).RevokedAt);
        Assert.Equal("NO_ONE_ON_DUTY", availability.Reason);
        Assert.Equal(HttpStatusCode.NoContent, current.StatusCode);
        Assert.Equal("DUTY_NOT_ACTIVE", await heartbeat.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
    }

    [Fact]
    public async Task Changer_de_ligne_d_entree_retire_l_ancienne()
    {
        var first = await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        var second = await _hotel.CreateLineAsync("Conciergerie", isGuestEntry: true, []);
        using var manager = _hotel.Manager;

        var lines = await (await manager.GetAsync($"{Prefix}/hotel/lines")).ReadAsync<List<LineView>>();

        Assert.False(lines.Single(l => l.Id == first.Id).IsGuestEntry);
        Assert.True(lines.Single(l => l.Id == second.Id).IsGuestEntry);
    }

    [Fact]
    public async Task Une_ligne_mal_reglee_est_refusee_avec_un_code_lisible()
    {
        using var manager = _hotel.Manager;

        var tooShort = await manager.PostAsJsonAsync($"{Prefix}/hotel/lines", new LineRequest("Réception", true, 3, null));
        var noName = await manager.PostAsJsonAsync($"{Prefix}/hotel/lines", new LineRequest("  ", true, 25, null));

        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Equal("INVALID_LINE_SETTINGS", await tooShort.ProblemCodeAsync());
        Assert.Equal("INVALID_LINE_SETTINGS", await noName.ProblemCodeAsync());
    }

    [Fact]
    public async Task Le_proprietaire_configure_sans_permission_explicite()
    {
        using var owner = _api.ClientFor(TestTokens.Employee(_hotel.HotelId.ToString(), [], isOwner: true, subject: Guid.NewGuid().ToString()));

        var response = await owner.PostAsJsonAsync($"{Prefix}/hotel/lines", new LineRequest("Réception", true, 25, null));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Le_proprietaire_ne_vaut_pas_pour_un_autre_hotel()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        using var otherOwner = _api.ClientFor(TestTokens.Employee(_otherHotel.HotelId.ToString(), [], isOwner: true));

        var lines = await (await otherOwner.GetAsync($"{Prefix}/hotel/lines")).ReadAsync<List<LineView>>();

        Assert.Empty(lines);
    }
}
