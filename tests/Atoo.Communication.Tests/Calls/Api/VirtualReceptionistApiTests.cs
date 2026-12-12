using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Calls.Realtime;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Calls.Api;

/// <summary>
/// Réceptionniste virtuel de bout en bout : réglage dans Business, appel pris
/// par l'agent, repli quand LiveKit ne répond pas, résumé de fin d'appel.
/// LiveKit, Hébergement et Services du séjour sont des doublures (<see cref="FakeAgent"/>).
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class VirtualReceptionistApiTests : IDisposable
{
    private const string Prefix = CallEndpoints.Prefix;
    private const string SummaryKey = "cle-du-resume-de-test-uniquement";

    private readonly PostgresFixture _database;
    private readonly CallsApi _api;
    private readonly HotelScenario _hotel;

    public VirtualReceptionistApiTests(PostgresFixture database)
    {
        _database = database;
        _api = new CallsApi(database, EnabledSettings);
        _hotel = new HotelScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    private static readonly Dictionary<string, string> EnabledSettings = new()
    {
        ["VirtualReceptionist:Enabled"] = "true",
        ["VirtualReceptionist:SummaryKeySha256"] = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(SummaryKey))),
    };

    private async Task<ReceptionistView> ConfigureAsync(bool enabled, ReceptionistMode mode, string? from = null, string? until = null, string? notes = null)
    {
        using var manager = _hotel.Manager;
        var response = await manager.PutAsJsonAsync($"{Prefix}/hotel/virtual-receptionist", new ReceptionistRequest(enabled, mode, from, until, notes));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<ReceptionistView>();
    }

    private async Task<(StartedCallView Call, Guid GuestId, string Reference)> CallAsync()
    {
        var (guestId, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using (guest)
        {
            var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.ReadAsync<StartedCallView>(), guestId, reference);
        }
    }

    private async Task<HttpResponseMessage> SendSummaryAsync(object body, string? key = SummaryKey)
    {
        using var http = _api.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/agent/summary") { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.Add(CallEndpoints.AgentKeyHeader, key);
        }
        return await http.SendAsync(request);
    }

    private static object Summary(Guid callId, string jobId, string summaryText) =>
        new { job_id = jobId, room_id = "RM_test", room = callId.ToString(), summary = summaryText };

    private async Task<HotelCallView> HotelViewAsync(Guid callId)
    {
        using var manager = _hotel.Manager;
        var calls = await (await manager.GetAsync($"{Prefix}/hotel/calls")).ReadAsync<List<HotelCallView>>();
        return calls.Single(c => c.Id == callId);
    }

    // ------------------------------------------------------------- Réglage

    [Fact]
    public async Task Un_hotel_qui_n_a_rien_regle_voit_le_receptionniste_desactive()
    {
        using var manager = _hotel.Manager;

        var view = await (await manager.GetAsync($"{Prefix}/hotel/virtual-receptionist")).ReadAsync<ReceptionistView>();

        Assert.False(view.Enabled);
        Assert.Equal(ReceptionistMode.WhenNoAnswer, view.Mode);
        Assert.Equal(VirtualReceptionist.NotesMaxLength, view.NotesMaxLength);
    }

    [Fact]
    public async Task Le_gerant_enregistre_le_reglage_et_le_relit()
    {
        await ConfigureAsync(true, ReceptionistMode.InsteadOfTeam, "22:00", "07:00", "Wifi : Baobab-Invites");
        using var manager = _hotel.Manager;

        var view = await (await manager.GetAsync($"{Prefix}/hotel/virtual-receptionist")).ReadAsync<ReceptionistView>();

        Assert.True(view.Enabled);
        Assert.Equal(ReceptionistMode.InsteadOfTeam, view.Mode);
        Assert.Equal("22:00", view.TeamOffFrom);
        Assert.Equal("07:00", view.TeamOffUntil);
        Assert.Equal("Wifi : Baobab-Invites", view.Notes);
    }

    [Fact]
    public async Task Un_receptionniste_ne_change_pas_le_reglage()
    {
        using var receptionist = _hotel.Staff(Guid.NewGuid());

        var response = await receptionist.PutAsJsonAsync($"{Prefix}/hotel/virtual-receptionist",
            new ReceptionistRequest(true, ReceptionistMode.InsteadOfTeam, null, null, null));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Le_reglage_d_un_hotel_n_est_ni_visible_ni_modifiable_par_un_autre()
    {
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer, notes: "Code du portail : [code]");
        var otherHotel = new HotelScenario(_api);
        using var otherManager = otherHotel.Manager;

        var seen = await (await otherManager.GetAsync($"{Prefix}/hotel/virtual-receptionist")).ReadAsync<ReceptionistView>();
        await otherManager.PutAsJsonAsync($"{Prefix}/hotel/virtual-receptionist", new ReceptionistRequest(false, ReceptionistMode.WhenNoAnswer, null, null, "x"));
        using var manager = _hotel.Manager;
        var mine = await (await manager.GetAsync($"{Prefix}/hotel/virtual-receptionist")).ReadAsync<ReceptionistView>();

        Assert.False(seen.Enabled);
        Assert.Equal(string.Empty, seen.Notes);
        Assert.True(mine.Enabled);
        Assert.Equal("Code du portail : [code]", mine.Notes);
    }

    [Theory]
    [InlineData("22h", "07:00")]
    [InlineData("22:00", null)]
    [InlineData("22:00", "22:00")]
    public async Task Une_plage_mal_ecrite_est_refusee_avec_un_code_lisible(string from, string? until)
    {
        using var manager = _hotel.Manager;

        var response = await manager.PutAsJsonAsync($"{Prefix}/hotel/virtual-receptionist",
            new ReceptionistRequest(true, ReceptionistMode.InsteadOfTeam, from, until, null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_RECEPTIONIST_SETTINGS", await response.ProblemCodeAsync());
    }

    // ------------------------------------------------ L'agent prend l'appel

    [Fact]
    public async Task A_la_place_de_l_equipe_l_agent_decroche_avec_la_fiche_de_l_hotel()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        await ConfigureAsync(true, ReceptionistMode.InsteadOfTeam, notes: "Wifi : Baobab-Invites");

        var (started, _, _) = await CallAsync();

        Assert.Equal(CallStatus.Answered, started.Call.Status);
        Assert.True(started.Call.VirtualReceptionist);
        Assert.Empty(_api.Notifier.For(started.Call.Id, CallEvents.Ringing));
        var dispatch = Assert.Single(_api.Agent.Dispatches);
        Assert.Equal(started.Call.Id.ToString(), dispatch.Room);
        Assert.Equal("atoo-receptionniste", dispatch.AgentName);
        var metadata = JsonSerializer.Deserialize<Dictionary<string, string>>(dispatch.Metadata)!;
        Assert.Equal("Hôtel du Plateau", metadata["hotelName"]);
        Assert.Equal("204", metadata["roomNumber"]);
        Assert.Contains("Petit-déjeuner continental", metadata["hotelInfo"], StringComparison.Ordinal);
        Assert.Contains("Wifi : Baobab-Invites", metadata["hotelInfo"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Personne_de_service_l_agent_repond_au_lieu_d_un_refus()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var availability = await (await guest.GetAsync($"{Prefix}/client/stays/{reference}/call-availability")).ReadAsync<AvailabilityView>();
        var started = await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>();

        Assert.True(availability.Available);
        Assert.True(started.Call.VirtualReceptionist);
    }

    [Fact]
    public async Task Sans_reponse_de_l_equipe_l_agent_prend_l_appel_a_la_fin_de_la_sonnerie()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa], ringTimeoutSeconds: 15);
        await _hotel.OnDutyAsync(awa);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        var (started, _, _) = await CallAsync();
        Assert.Equal(CallStatus.Ringing, started.Call.Status);

        _api.Clock.Advance(TimeSpan.FromSeconds(16));
        await _api.RunTimersAsync();

        var view = await HotelViewAsync(started.Call.Id);
        Assert.Equal(CallStatus.Answered, view.Status);
        Assert.True(view.AnsweredByAgent);
        Assert.Single(_api.Notifier.For(started.Call.Id, CallEvents.StopRinging));
        Assert.Single(_api.Notifier.For(started.Call.Id, CallEvents.Answered));
        Assert.Single(_api.Agent.Dispatches);
    }

    [Fact]
    public async Task LiveKit_injoignable_a_la_place_de_l_equipe_l_equipe_sonne_comme_avant()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        await ConfigureAsync(true, ReceptionistMode.InsteadOfTeam);
        _api.Agent.LiveKitDown = true;

        var (started, _, _) = await CallAsync();

        Assert.Equal(CallStatus.Ringing, started.Call.Status);
        Assert.False(started.Call.VirtualReceptionist);
        Assert.Single(_api.Notifier.For(started.Call.Id, CallEvents.Ringing));
    }

    [Fact]
    public async Task LiveKit_injoignable_et_personne_de_service_le_voyageur_a_la_reponse_d_avant()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        _api.Agent.LiveKitDown = true;
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal("NO_ONE_ON_DUTY", await response.ProblemCodeAsync());
        using var manager = _hotel.Manager;
        var calls = await (await manager.GetAsync($"{Prefix}/hotel/calls")).ReadAsync<List<HotelCallView>>();
        Assert.Equal(CallStatus.Missed, Assert.Single(calls).Status);
    }

    [Fact]
    public async Task LiveKit_injoignable_a_la_fin_de_la_sonnerie_l_appel_est_manque_comme_avant()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa], ringTimeoutSeconds: 15);
        await _hotel.OnDutyAsync(awa);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        var (started, _, _) = await CallAsync();
        _api.Agent.LiveKitDown = true;

        _api.Clock.Advance(TimeSpan.FromSeconds(16));
        await _api.RunTimersAsync();

        var view = await HotelViewAsync(started.Call.Id);
        Assert.Equal(CallStatus.Missed, view.Status);
        Assert.False(view.AnsweredByAgent);
        Assert.Single(_api.Notifier.For(started.Call.Id, CallEvents.Missed));
    }

    [Fact]
    public async Task Interrupteur_general_ferme_rien_ne_part_chez_LiveKit()
    {
        // Même hôtel, même réglage, mais service sans VirtualReceptionist:Enabled.
        using var closed = new CallsApi(_database);
        var hotel = new HotelScenario(closed);
        await hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        using (var manager = hotel.Manager)
        {
            await manager.PutAsJsonAsync($"{Prefix}/hotel/virtual-receptionist", new ReceptionistRequest(true, ReceptionistMode.InsteadOfTeam, null, null, null));
        }
        var (_, reference, guest) = await hotel.GuestAsync(closed.Clock.GetUtcNow());

        var response = await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        Assert.Equal("NO_ONE_ON_DUTY", await response.ProblemCodeAsync());
        Assert.Empty(closed.Agent.Dispatches);
    }

    [Fact]
    public async Task Le_voyageur_raccroche_la_salle_de_l_agent_est_fermee()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        var started = await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>();

        var response = await guest.PostAsync($"{Prefix}/client/calls/{started.Call.Id}/hangup", null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(started.Call.Id.ToString(), _api.Agent.DeletedRooms);
    }

    [Fact]
    public async Task Un_appel_avec_l_agent_est_coupe_au_bout_de_dix_minutes()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        var (started, _, _) = await CallAsync();

        _api.Clock.Advance(GuestCall.AgentMaxDuration + TimeSpan.FromSeconds(1));
        await _api.RunTimersAsync();

        var view = await HotelViewAsync(started.Call.Id);
        Assert.Equal(CallEndReason.MaxDurationReached, view.EndReason);
        Assert.Contains(started.Call.Id.ToString(), _api.Agent.DeletedRooms);
    }

    [Fact]
    public async Task Un_employe_ne_decroche_pas_un_appel_deja_pris_par_l_agent()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        await ConfigureAsync(true, ReceptionistMode.InsteadOfTeam);
        var (started, _, _) = await CallAsync();
        using var staff = _hotel.Staff(awa);

        var response = await staff.PostAsync($"{Prefix}/hotel/calls/{started.Call.Id}/answer", null);

        Assert.Equal("CALL_ALREADY_ANSWERED", await response.ProblemCodeAsync());
    }

    // ------------------------------------------------------------ Résumé

    private async Task<StartedCallView> AgentCallAsync()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        return (await CallAsync()).Call;
    }

    private const string FullSummary = """
        ```json
        {"language":"en","requests":[{"category":"housekeeping","details":"Two extra towels, room 204"},{"category":"HACK","details":"ignored"}],
         "messages":[{"subject":"Late check-out on Sunday","callback":true}],"questions":["Breakfast hours"]}
        ```
        """;

    [Fact]
    public async Task Le_resume_termine_l_appel_le_met_a_rappeler_et_cree_les_demandes()
    {
        var started = await AgentCallAsync();

        var response = await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", FullSummary));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var view = await HotelViewAsync(started.Call.Id);
        Assert.Equal(CallStatus.Ended, view.Status);
        Assert.Equal(CallEndReason.AgentFinished, view.EndReason);
        Assert.True(view.CallbackRequested);
        Assert.Equal("en", view.AgentSummary!.Language);
        // Catégorie inconnue écartée : seule la liste fermée passe.
        var request = Assert.Single(_api.Agent.Requests);
        Assert.Equal("HOUSEKEEPING", request.Request.Category);
        Assert.Equal(started.Call.Id.ToString(), Assert.Single(_api.Agent.DeletedRooms));
        Assert.Single(_api.Notifier.For(started.Call.Id, CallEvents.Ended));
    }

    [Fact]
    public async Task Un_incident_reste_dans_le_resume_sans_devenir_une_demande_de_conciergerie()
    {
        var started = await AgentCallAsync();
        const string text = """
            {"language":"fr","requests":[{"category":"incident","details":"Fuite dans la douche"},{"category":"HOUSEKEEPING","details":"2 couvertures en plus"}],
             "messages":[],"questions":[]}
            """;

        var response = await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", text));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var view = await HotelViewAsync(started.Call.Id);
        // Gardé pour Business, qui le fait signaler à la maintenance.
        Assert.Contains(view.AgentSummary!.Requests, r => r.Category == "INCIDENT" && r.Details == "Fuite dans la douche");
        // Seule la vraie demande part en Conciergerie.
        var request = Assert.Single(_api.Agent.Requests);
        Assert.Equal("HOUSEKEEPING", request.Request.Category);
        // Pas de message : l'appel n'est pas « à rappeler » pour autant.
        Assert.False(view.CallbackRequested);
    }

    [Fact]
    public async Task Le_voyageur_relit_ce_qui_a_ete_transmis_sans_categorie_ni_texte_illisible()
    {
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, []);
        await ConfigureAsync(true, ReceptionistMode.WhenNoAnswer);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        using (guest)
        {
            var started = await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>();
            Assert.True(started.Call.VirtualReceptionist);
            Assert.Null(started.Call.Transmitted);

            await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", FullSummary));
            var response = await guest.GetAsync($"{Prefix}/client/calls/{started.Call.Id}");
            var raw = await response.Content.ReadAsStringAsync();
            var view = System.Text.Json.JsonSerializer.Deserialize<GuestCallView>(raw, Json.Options)!;

            Assert.Equal(["Two extra towels, room 204"], view.Transmitted!.Requests);
            Assert.Equal(["Late check-out on Sunday"], view.Transmitted.Messages);
            Assert.Equal(["Breakfast hours"], view.Transmitted.Questions);
            // Ni catégorie interne, ni identifiant d'employé dans ce que lit le voyageur.
            Assert.DoesNotContain("HOUSEKEEPING", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("unreadable", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("answeredBy", raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Le_meme_resume_renvoye_ne_cree_pas_de_doublon()
    {
        var started = await AgentCallAsync();

        await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", FullSummary));
        var again = await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", FullSummary));

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        // Deux envois, même identifiant : Services du séjour n'en garde qu'une.
        Assert.Single(_api.Agent.Requests.Select(r => r.SourceId).Distinct());
    }

    [Fact]
    public async Task Un_resume_illisible_est_garde_et_l_appel_passe_a_rappeler()
    {
        var started = await AgentCallAsync();

        await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", "Le voyageur veut parler au gérant."));

        var view = await HotelViewAsync(started.Call.Id);
        Assert.True(view.CallbackRequested);
        Assert.Equal("Le voyageur veut parler au gérant.", view.AgentSummary!.Unreadable);
        Assert.Empty(_api.Agent.Requests);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("mauvaise-cle")]
    [InlineData("")]
    public async Task Sans_la_bonne_cle_le_resume_est_refuse_sans_rien_toucher(string? key)
    {
        var started = await AgentCallAsync();

        var response = await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", FullSummary), key);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(CallStatus.Answered, (await HotelViewAsync(started.Call.Id)).Status);
        Assert.Empty(_api.Agent.Requests);
    }

    [Fact]
    public async Task Interrupteur_general_ferme_meme_la_bonne_cle_est_refusee()
    {
        using var closed = new CallsApi(_database);
        using var http = closed.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/agent/summary")
        {
            Content = JsonContent.Create(Summary(Guid.NewGuid(), "AJ_1", "{}")),
        };
        request.Headers.Add(CallEndpoints.AgentKeyHeader, SummaryKey);

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Un_resume_pour_un_appel_que_l_agent_n_a_pas_pris_est_introuvable()
    {
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (started, _, _) = await CallAsync();

        var staffCall = await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", FullSummary));
        var unknown = await SendSummaryAsync(Summary(Guid.NewGuid(), "AJ_1", FullSummary));
        var notAGuid = await SendSummaryAsync(new { job_id = "AJ_1", room = "salle-quelconque", summary = "{}" });

        Assert.Equal(HttpStatusCode.NotFound, staffCall.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notAGuid.StatusCode);
        Assert.Equal(CallStatus.Ringing, (await HotelViewAsync(started.Call.Id)).Status);
    }

    [Fact]
    public async Task Un_resume_trop_gros_est_refuse_avant_lecture()
    {
        var started = await AgentCallAsync();

        var response = await SendSummaryAsync(Summary(started.Call.Id, "AJ_1", new string('x', CallEndpoints.AgentSummaryBodyLimit + 1)));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }
}
