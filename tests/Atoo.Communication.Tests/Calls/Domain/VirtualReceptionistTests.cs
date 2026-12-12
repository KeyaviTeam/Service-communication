using Atoo.Communication.Api.Calls.Domain;
using static Atoo.Communication.Tests.Calls.Domain.Given;

namespace Atoo.Communication.Tests.Calls.Domain;

/// <summary>
/// Réceptionniste virtuel : son réglage par hôtel, et la façon dont il prend
/// un appel (à la place de l'équipe, ou quand personne ne décroche).
/// </summary>
public sealed class VirtualReceptionistTests
{
    private static readonly TimeSpan BackupTimeout = TimeSpan.FromSeconds(20);
    private static readonly Guid Manager = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    private static VirtualReceptionist Configured(bool enabled, ReceptionistMode mode, TimeOnly? from = null, TimeOnly? until = null, string? notes = null)
    {
        var receptionist = VirtualReceptionist.DisabledFor(Hotel, Now);
        receptionist.Configure(enabled, mode, from, until, notes, Manager, Now);
        return receptionist;
    }

    private static DateTimeOffset At(int hour, int minute = 0) => new(2026, 12, 2, hour, minute, 0, TimeSpan.Zero);

    // ------------------------------------------------------------- Réglage

    [Fact]
    public void Un_hotel_qui_n_a_rien_choisi_n_a_pas_de_receptionniste()
    {
        var receptionist = VirtualReceptionist.DisabledFor(Hotel, Now);

        Assert.False(receptionist.Enabled);
        Assert.False(receptionist.TakesUnansweredCalls);
        Assert.False(receptionist.ReplacesTeamAt(Now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Quand_personne_ne_decroche_il_ne_remplace_jamais_l_equipe()
    {
        var receptionist = Configured(enabled: true, ReceptionistMode.WhenNoAnswer);

        Assert.True(receptionist.TakesUnansweredCalls);
        Assert.False(receptionist.ReplacesTeamAt(Now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void Une_plage_n_est_gardee_qu_a_la_place_de_l_equipe()
    {
        var receptionist = Configured(enabled: true, ReceptionistMode.WhenNoAnswer, new TimeOnly(22, 0), new TimeOnly(7, 0));

        Assert.Null(receptionist.TeamOffFrom);
        Assert.Null(receptionist.TeamOffUntil);
    }

    [Fact]
    public void A_la_place_de_l_equipe_sans_plage_il_prend_tout_le_temps()
    {
        var receptionist = Configured(enabled: true, ReceptionistMode.InsteadOfTeam);

        Assert.True(receptionist.ReplacesTeamAt(At(3), TimeZoneInfo.Utc));
        Assert.True(receptionist.ReplacesTeamAt(At(15), TimeZoneInfo.Utc));
    }

    [Theory]
    [InlineData(21, 59, false)]
    [InlineData(22, 0, true)]
    [InlineData(2, 30, true)]
    [InlineData(6, 59, true)]
    [InlineData(7, 0, false)]
    [InlineData(12, 0, false)]
    public void Une_plage_de_nuit_passe_minuit(int hour, int minute, bool replaces)
    {
        var receptionist = Configured(enabled: true, ReceptionistMode.InsteadOfTeam, new TimeOnly(22, 0), new TimeOnly(7, 0));

        Assert.Equal(replaces, receptionist.ReplacesTeamAt(At(hour, minute), TimeZoneInfo.Utc));
    }

    [Fact]
    public void La_plage_se_juge_a_l_heure_de_l_hotel()
    {
        // Plage 22 h → 7 h à l'hôtel (UTC+1) : 21 h 30 UTC = 22 h 30 à l'hôtel.
        var hotelZone = TimeZoneInfo.CreateCustomTimeZone("UTC+1", TimeSpan.FromHours(1), "UTC+1", "UTC+1");
        var receptionist = Configured(enabled: true, ReceptionistMode.InsteadOfTeam, new TimeOnly(22, 0), new TimeOnly(7, 0));

        Assert.True(receptionist.ReplacesTeamAt(At(21, 30), hotelZone));
        Assert.False(receptionist.ReplacesTeamAt(At(21, 30), TimeZoneInfo.Utc));
    }

    [Fact]
    public void Desactive_il_ne_prend_rien_quel_que_soit_le_mode()
    {
        var receptionist = Configured(enabled: false, ReceptionistMode.InsteadOfTeam);

        Assert.False(receptionist.ReplacesTeamAt(Now, TimeZoneInfo.Utc));
        Assert.False(receptionist.TakesUnansweredCalls);
    }

    [Fact]
    public void Une_plage_incomplete_ou_vide_est_refusee()
    {
        var receptionist = VirtualReceptionist.DisabledFor(Hotel, Now);

        Assert.Equal(RuleCode.InvalidReceptionistSettings,
            Refusal(() => receptionist.Configure(true, ReceptionistMode.InsteadOfTeam, new TimeOnly(22, 0), null, null, Manager, Now)));
        Assert.Equal(RuleCode.InvalidReceptionistSettings,
            Refusal(() => receptionist.Configure(true, ReceptionistMode.InsteadOfTeam, new TimeOnly(22, 0), new TimeOnly(22, 0), null, Manager, Now)));
    }

    [Fact]
    public void Un_mode_inconnu_est_refuse()
    {
        Assert.Equal(RuleCode.InvalidReceptionistSettings,
            Refusal(() => VirtualReceptionist.DisabledFor(Hotel, Now).Configure(true, (ReceptionistMode)42, null, null, null, Manager, Now)));
    }

    [Fact]
    public void Les_infos_libres_sont_bornees_et_nettoyees()
    {
        Assert.Equal("Wifi : Baobab", Configured(true, ReceptionistMode.WhenNoAnswer, notes: "  Wifi : Baobab \n").Notes);
        Assert.Equal(RuleCode.InvalidReceptionistSettings,
            Refusal(() => Configured(true, ReceptionistMode.WhenNoAnswer, notes: new string('x', VirtualReceptionist.NotesMaxLength + 1))));
    }

    // ---------------------------------------------- L'agent prend l'appel

    [Fact]
    public void A_la_place_de_l_equipe_l_appel_est_decroche_par_l_agent_sans_sonner()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);

        // Même état qu'un décroché : les applis installées savent l'afficher.
        Assert.Equal(CallStatus.Answered, call.Status);
        Assert.True(call.AnsweredByAgent);
        Assert.Null(call.AnsweredBy);
        Assert.Empty(call.Rings);
        Assert.True(call.IsOngoing);
    }

    [Fact]
    public void L_agent_n_appelle_jamais_pour_un_autre_hotel()
    {
        var otherHotelLine = CallLine.Create(OtherHotel, "Réception", isGuestEntry: true, CallLine.DefaultRingTimeout, Now);

        Assert.ThrowsAny<ArgumentException>(() => GuestCall.StartWithAgent(Stay(), otherHotelLine, Guest, Now));
    }

    [Fact]
    public void Sans_reponse_l_agent_prend_l_appel_au_lieu_de_le_manquer()
    {
        var call = RingingCall();

        var result = call.AdvanceRinging([], BackupTimeout, call.RingDeadline, agentTakesOver: true);

        Assert.Equal(RingAdvance.HandedToAgent, result);
        Assert.Equal(CallStatus.Answered, call.Status);
        Assert.True(call.AnsweredByAgent);
        Assert.Null(call.EndedAt);
    }

    [Fact]
    public void L_agent_attend_que_le_secours_ait_sonne()
    {
        var call = RingingCall();

        Assert.Equal(RingAdvance.Escalated, call.AdvanceRinging([Chef], BackupTimeout, call.RingDeadline, agentTakesOver: true));
        Assert.Equal(RingAdvance.HandedToAgent, call.AdvanceRinging([Chef], BackupTimeout, call.RingDeadline, agentTakesOver: true));
    }

    [Fact]
    public void Sans_option_l_appel_sans_reponse_reste_manque_comme_avant()
    {
        var call = RingingCall();

        Assert.Equal(RingAdvance.Missed, call.AdvanceRinging([], BackupTimeout, call.RingDeadline));
        Assert.False(call.AnsweredByAgent);
    }

    [Fact]
    public void Un_employe_ne_peut_pas_decrocher_ni_raccrocher_un_appel_de_l_agent()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);

        Assert.Equal(RuleCode.CallAlreadyAnswered, Refusal(() => call.Answer(Awa, Now)));
        Assert.Equal(RuleCode.NotCallParticipant, Refusal(() => call.HangUpByStaff(Awa, Now)));
    }

    [Fact]
    public void Agent_injoignable_l_appel_redevient_un_appel_manque_a_rappeler()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);

        Assert.True(call.AgentUnavailable(Now));

        Assert.Equal(CallStatus.Missed, call.Status);
        Assert.False(call.AnsweredByAgent);
        Assert.False(call.IsOngoing);
        call.ClaimCallback(Awa, Now);
        Assert.Equal(Awa, call.CallbackClaimedBy);
    }

    [Fact]
    public void Agent_injoignable_ne_touche_pas_un_appel_qu_il_n_avait_pas()
    {
        var call = RingingCall();

        Assert.False(call.AgentUnavailable(Now));
        Assert.Equal(CallStatus.Ringing, call.Status);
    }

    [Fact]
    public void Le_voyageur_raccroche_l_appel_de_l_agent_se_termine()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);

        call.HangUpByCaller(Guest, Now.AddMinutes(2));

        Assert.Equal(CallStatus.Ended, call.Status);
        Assert.Equal(CallEndReason.CallerHungUp, call.EndReason);
    }

    [Fact]
    public void Un_appel_avec_l_agent_est_coupe_plus_tot_qu_avec_un_employe()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);

        Assert.False(call.EndIfTooLong(Now + GuestCall.AgentMaxDuration - TimeSpan.FromSeconds(1)));
        Assert.True(call.EndIfTooLong(Now + GuestCall.AgentMaxDuration));
        Assert.Equal(CallEndReason.MaxDurationReached, call.EndReason);
    }

    // ------------------------------------------------------------ Résumé

    [Fact]
    public void Le_resume_termine_l_appel_et_un_message_le_met_a_rappeler()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);

        Assert.True(call.RecordAgentSummary("job-1", "{}", callbackRequested: true, Now.AddMinutes(3)));

        Assert.Equal(CallStatus.Ended, call.Status);
        Assert.Equal(CallEndReason.AgentFinished, call.EndReason);
        Assert.True(call.CallbackRequested);
        call.CompleteCallback(Awa, Now.AddMinutes(10));
        Assert.NotNull(call.CallbackDoneAt);
    }

    [Fact]
    public void Le_resume_apres_le_raccroche_garde_la_raison_de_fin()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);
        call.HangUpByCaller(Guest, Now.AddMinutes(2));

        call.RecordAgentSummary("job-1", "{}", callbackRequested: false, Now.AddMinutes(3));

        Assert.Equal(CallEndReason.CallerHungUp, call.EndReason);
        Assert.Equal(RuleCode.CallbackNotAvailable, Refusal(() => call.ClaimCallback(Awa, Now)));
    }

    [Fact]
    public void Le_meme_resume_recu_deux_fois_n_est_applique_qu_une_fois()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);
        call.RecordAgentSummary("job-1", "{\"a\":1}", callbackRequested: false, Now);

        Assert.False(call.RecordAgentSummary("job-1", "{\"a\":2}", callbackRequested: true, Now));
        Assert.Equal("{\"a\":1}", call.AgentSummaryJson);
        Assert.False(call.CallbackRequested);
    }

    [Fact]
    public void Un_second_resume_d_une_autre_session_est_refuse()
    {
        var call = GuestCall.StartWithAgent(Stay(), ReceptionLine(), Guest, Now);
        call.RecordAgentSummary("job-1", "{}", callbackRequested: false, Now);

        Assert.Equal(RuleCode.CallNotFound, Refusal(() => call.RecordAgentSummary("job-2", "{}", callbackRequested: true, Now)));
    }

    [Fact]
    public void Un_resume_pour_un_appel_que_l_agent_n_a_pas_pris_est_refuse()
    {
        var call = RingingCall();

        // Même réponse qu'un appel inexistant : un tiers n'apprend rien.
        Assert.Equal(RuleCode.CallNotFound, Refusal(() => call.RecordAgentSummary("job-1", "{}", callbackRequested: true, Now)));
    }
}
