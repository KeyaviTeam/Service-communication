using Atoo.Communication.Api.Calls.Domain;
using static Atoo.Communication.Tests.Calls.Domain.Given;

namespace Atoo.Communication.Tests.Calls.Domain;

/// <summary>Cycle de vie d'un appel : docs/contrat-appels.md, section 3.</summary>
public sealed class GuestCallTests
{
    private static readonly TimeSpan BackupTimeout = TimeSpan.FromSeconds(20);

    // ------------------------------------------------------------- Lancement

    [Fact]
    public void Un_appel_sonne_chez_les_postes_de_service_de_la_ligne()
    {
        var call = RingingCall();

        Assert.Equal(CallStatus.Ringing, call.Status);
        Assert.Equal(RingStage.Primary, call.Stage);
        Assert.Equal(Now + CallLine.DefaultRingTimeout, call.RingDeadline);
        Assert.Equal([Awa, Brice], call.Rings.Select(r => r.EmployeeId));
        Assert.Equal("Mariam Koné", call.CallerName);
        Assert.Equal("204", call.RoomNumber);
    }

    [Fact]
    public void Personne_de_service_l_appel_n_est_pas_lance()
    {
        Assert.Equal(RuleCode.NoOneOnDuty,
            Refusal(() => GuestCall.Start(Stay(), ReceptionLine(), Guest, [], Now)));
    }

    [Fact]
    public void Personne_sur_la_reception_mais_du_monde_au_secours_le_secours_sonne_d_emblee()
    {
        var call = GuestCall.Start(Stay(), ReceptionLine(), Guest, lineTargets: [], backupTargets: [Chef], BackupTimeout, Now);

        Assert.Equal(RingStage.Backup, call.Stage);
        Assert.Equal(Now + BackupTimeout, call.RingDeadline);
        Assert.Equal(Chef, Assert.Single(call.Rings).EmployeeId);
    }

    [Fact]
    public void Un_appel_parti_au_secours_ne_bascule_plus_ensuite()
    {
        var call = GuestCall.Start(Stay(), ReceptionLine(), Guest, lineTargets: [], backupTargets: [Chef], BackupTimeout, Now);

        Assert.Equal(RingAdvance.Missed, call.AdvanceRinging([Outsider], BackupTimeout, call.RingDeadline));
    }

    [Fact]
    public void Du_monde_sur_la_reception_le_secours_attend_son_tour()
    {
        var call = GuestCall.Start(Stay(), ReceptionLine(), Guest, lineTargets: [Awa], backupTargets: [Chef], BackupTimeout, Now);

        Assert.Equal(RingStage.Primary, call.Stage);
        Assert.Equal(Awa, Assert.Single(call.Rings).EmployeeId);
    }

    [Fact]
    public void Un_meme_poste_ne_sonne_qu_une_fois()
    {
        var call = GuestCall.Start(Stay(), ReceptionLine(), Guest, [Awa, Awa], Now);

        Assert.Single(call.Rings);
    }

    [Fact]
    public void On_n_appelle_jamais_la_ligne_d_un_autre_hotel()
    {
        var otherHotelLine = CallLine.Create(OtherHotel, "Réception", isGuestEntry: true, CallLine.DefaultRingTimeout, Now);

        Assert.ThrowsAny<ArgumentException>(() => GuestCall.Start(Stay(), otherHotelLine, Guest, [Awa], Now));
    }

    [Fact]
    public void Un_voyageur_n_appelle_que_la_ligne_d_entree()
    {
        var kitchen = CallLine.Create(Hotel, "Cuisine", isGuestEntry: false, CallLine.DefaultRingTimeout, Now);

        Assert.ThrowsAny<ArgumentException>(() => GuestCall.Start(Stay(), kitchen, Guest, [Awa], Now));
    }

    // -------------------------------------------------------------- Décroché

    [Fact]
    public void Le_premier_qui_decroche_prend_l_appel()
    {
        var call = RingingCall();

        call.Answer(Awa, Now.AddSeconds(5));

        Assert.Equal(CallStatus.Answered, call.Status);
        Assert.Equal(Awa, call.AnsweredBy);
        Assert.Equal(Now.AddSeconds(5), call.AnsweredAt);
        Assert.Equal(RuleCode.CallAlreadyAnswered, Refusal(() => call.Answer(Brice, Now.AddSeconds(6))));
    }

    [Fact]
    public void Decrocher_deux_fois_de_suite_n_est_pas_une_erreur()
    {
        // Réseau instable : l'application renvoie sa demande.
        var call = RingingCall();
        call.Answer(Awa, Now.AddSeconds(5));

        call.Answer(Awa, Now.AddSeconds(6));

        Assert.Equal(Now.AddSeconds(5), call.AnsweredAt);
    }

    [Fact]
    public void Un_poste_qui_n_a_pas_sonne_ne_peut_pas_decrocher()
    {
        Assert.Equal(RuleCode.NotARingTarget, Refusal(() => RingingCall().Answer(Outsider, Now)));
    }

    [Fact]
    public void On_ne_decroche_pas_un_appel_qui_ne_sonne_plus()
    {
        var call = RingingCall();
        call.HangUpByCaller(Guest, Now.AddSeconds(3));

        Assert.Equal(RuleCode.CallNotRinging, Refusal(() => call.Answer(Awa, Now.AddSeconds(4))));
    }

    // ----------------------------------------------------------------- Refus

    [Fact]
    public void Refuser_ne_fait_taire_que_son_propre_poste()
    {
        var call = RingingCall();

        call.Decline(Awa, Now.AddSeconds(2));

        Assert.Equal(CallStatus.Ringing, call.Status);
        Assert.False(call.EveryoneDeclined);
        Assert.Equal(RuleCode.NotARingTarget, Refusal(() => call.Answer(Awa, Now.AddSeconds(3))));
        call.Answer(Brice, Now.AddSeconds(3));
        Assert.Equal(Brice, call.AnsweredBy);
    }

    [Fact]
    public void Un_poste_qui_n_a_pas_sonne_ne_peut_pas_refuser()
    {
        Assert.Equal(RuleCode.NotARingTarget, Refusal(() => RingingCall().Decline(Outsider, Now)));
    }

    [Fact]
    public void Si_tout_le_monde_refuse_la_bascule_est_immediate()
    {
        var call = RingingCall();
        call.Decline(Awa, Now.AddSeconds(1));
        call.Decline(Brice, Now.AddSeconds(2));

        Assert.True(call.EveryoneDeclined);

        // Le délai de 25 s n'est pas écoulé, mais attendre ne servirait à rien.
        var advance = call.AdvanceRinging([Chef], BackupTimeout, Now.AddSeconds(2));

        Assert.Equal(RingAdvance.Escalated, advance);
        // Le chef sonne maintenant et n'a rien refusé.
        Assert.False(call.EveryoneDeclined);
    }

    // --------------------------------------------- Délai, bascule et manqué

    [Fact]
    public void Avant_le_delai_rien_ne_change()
    {
        var call = RingingCall();

        var advance = call.AdvanceRinging([Chef], BackupTimeout, Now.AddSeconds(24));

        Assert.Equal(RingAdvance.None, advance);
        Assert.Equal(RingStage.Primary, call.Stage);
    }

    [Fact]
    public void Apres_le_delai_la_ligne_de_secours_sonne_en_renfort()
    {
        var call = RingingCall();
        var deadline = call.RingDeadline;

        var advance = call.AdvanceRinging([Chef], BackupTimeout, deadline);

        Assert.Equal(RingAdvance.Escalated, advance);
        Assert.Equal(RingStage.Backup, call.Stage);
        Assert.Equal(deadline + BackupTimeout, call.RingDeadline);
        Assert.Contains(call.Rings, r => r.EmployeeId == Chef && r.Stage == RingStage.Backup);
    }

    [Fact]
    public void Apres_la_bascule_la_ligne_appelee_peut_toujours_decrocher()
    {
        var call = RingingCall();
        call.AdvanceRinging([Chef], BackupTimeout, call.RingDeadline);

        call.Answer(Brice, call.RingDeadline.AddSeconds(-1));

        Assert.Equal(Brice, call.AnsweredBy);
    }

    [Fact]
    public void Sans_ligne_de_secours_l_appel_est_manque()
    {
        var call = RingingCall();
        var deadline = call.RingDeadline;

        var advance = call.AdvanceRinging([], BackupTimeout, deadline);

        Assert.Equal(RingAdvance.Missed, advance);
        Assert.Equal(CallStatus.Missed, call.Status);
        Assert.Equal(deadline, call.EndedAt);
    }

    [Fact]
    public void Une_seule_bascule_puis_l_appel_est_manque()
    {
        var call = RingingCall();
        call.AdvanceRinging([Chef], BackupTimeout, call.RingDeadline);

        // Même avec du monde « de secours », on ne bascule pas une seconde fois.
        var advance = call.AdvanceRinging([Outsider], BackupTimeout, call.RingDeadline);

        Assert.Equal(RingAdvance.Missed, advance);
        Assert.DoesNotContain(call.Rings, r => r.EmployeeId == Outsider);
    }

    [Fact]
    public void Une_ligne_de_secours_dont_tout_le_monde_a_deja_sonne_ne_compte_pas()
    {
        // Awa est membre des deux lignes : elle a déjà sonné, rien de neuf à ajouter.
        var call = RingingCall();

        var advance = call.AdvanceRinging([Awa], BackupTimeout, call.RingDeadline);

        Assert.Equal(RingAdvance.Missed, advance);
    }

    [Fact]
    public void Le_minuteur_n_a_aucun_effet_sur_un_appel_deja_decroche()
    {
        var call = RingingCall();
        call.Answer(Awa, Now.AddSeconds(24));

        var advance = call.AdvanceRinging([Chef], BackupTimeout, Now.AddSeconds(25));

        Assert.Equal(RingAdvance.None, advance);
        Assert.Equal(CallStatus.Answered, call.Status);
    }

    // ------------------------------------------------------------ Raccrocher

    [Fact]
    public void Le_voyageur_qui_raccroche_avant_la_reponse_annule_l_appel()
    {
        var call = RingingCall();

        call.HangUpByCaller(Guest, Now.AddSeconds(4));

        Assert.Equal(CallStatus.Cancelled, call.Status);
        Assert.Equal(Now.AddSeconds(4), call.EndedAt);
    }

    [Fact]
    public void Le_voyageur_qui_raccroche_en_conversation_termine_l_appel()
    {
        var call = RingingCall();
        call.Answer(Awa, Now.AddSeconds(5));

        call.HangUpByCaller(Guest, Now.AddMinutes(2));

        Assert.Equal(CallStatus.Ended, call.Status);
        Assert.Equal(CallEndReason.CallerHungUp, call.EndReason);
    }

    [Fact]
    public void Un_autre_voyageur_ne_peut_pas_raccrocher_mon_appel()
    {
        Assert.Equal(RuleCode.NotCallParticipant,
            Refusal(() => RingingCall().HangUpByCaller(Guid.NewGuid(), Now)));
    }

    [Fact]
    public void Raccrocher_un_appel_deja_termine_n_est_pas_une_erreur()
    {
        var call = RingingCall();
        call.HangUpByCaller(Guest, Now.AddSeconds(4));

        call.HangUpByCaller(Guest, Now.AddSeconds(5));

        Assert.Equal(Now.AddSeconds(4), call.EndedAt);
    }

    [Fact]
    public void L_employe_en_ligne_raccroche()
    {
        var call = RingingCall();
        call.Answer(Awa, Now.AddSeconds(5));

        call.HangUpByStaff(Awa, Now.AddMinutes(3));

        Assert.Equal(CallStatus.Ended, call.Status);
        Assert.Equal(CallEndReason.StaffHungUp, call.EndReason);
    }

    [Fact]
    public void Un_collegue_ne_peut_pas_raccrocher_a_la_place_de_celui_qui_est_en_ligne()
    {
        var call = RingingCall();
        call.Answer(Awa, Now.AddSeconds(5));

        Assert.Equal(RuleCode.NotCallParticipant, Refusal(() => call.HangUpByStaff(Brice, Now.AddSeconds(6))));
    }

    [Fact]
    public void Un_employe_ne_raccroche_pas_un_appel_qui_sonne_il_le_refuse()
    {
        Assert.Equal(RuleCode.CallNotAnswered, Refusal(() => RingingCall().HangUpByStaff(Awa, Now)));
    }

    // -------------------------------------------------------- Durée maximale

    [Fact]
    public void Une_conversation_est_coupee_apres_30_minutes()
    {
        var call = RingingCall();
        call.Answer(Awa, Now);

        Assert.False(call.EndIfTooLong(Now + GuestCall.MaxDuration - TimeSpan.FromSeconds(1)));
        Assert.True(call.EndIfTooLong(Now + GuestCall.MaxDuration));
        Assert.Equal(CallEndReason.MaxDurationReached, call.EndReason);
    }

    // ---------------------------------------------------------------- Rappel

    private static GuestCall MissedCall()
    {
        var call = RingingCall();
        call.AdvanceRinging([], BackupTimeout, call.RingDeadline);
        return call;
    }

    [Fact]
    public void Un_appel_manque_se_prend_en_charge_puis_se_clot()
    {
        var call = MissedCall();

        call.ClaimCallback(Awa, Now.AddMinutes(1));
        call.CompleteCallback(Awa, Now.AddMinutes(4));

        Assert.Equal(Awa, call.CallbackClaimedBy);
        Assert.Equal(Now.AddMinutes(4), call.CallbackDoneAt);
    }

    [Fact]
    public void Un_rappel_pris_par_un_collegue_ne_se_prend_pas_une_seconde_fois()
    {
        var call = MissedCall();
        call.ClaimCallback(Awa, Now.AddMinutes(1));

        Assert.Equal(RuleCode.CallbackAlreadyClaimed, Refusal(() => call.ClaimCallback(Brice, Now.AddMinutes(2))));
        Assert.Equal(RuleCode.CallbackAlreadyClaimed, Refusal(() => call.CompleteCallback(Brice, Now.AddMinutes(2))));
    }

    [Fact]
    public void Clore_un_rappel_non_pris_le_prend_au_passage()
    {
        var call = MissedCall();

        call.CompleteCallback(Brice, Now.AddMinutes(2));

        Assert.Equal(Brice, call.CallbackClaimedBy);
    }

    [Fact]
    public void Pas_de_rappel_pour_un_appel_qui_n_a_pas_ete_manque()
    {
        Assert.Equal(RuleCode.CallbackNotAvailable, Refusal(() => RingingCall().ClaimCallback(Awa, Now)));
    }

    [Fact]
    public void Un_rappel_clos_ne_se_reprend_pas()
    {
        var call = MissedCall();
        call.CompleteCallback(Awa, Now.AddMinutes(2));

        Assert.Equal(RuleCode.CallbackNotAvailable, Refusal(() => call.ClaimCallback(Awa, Now.AddMinutes(3))));
    }

    // ----------------------------------------------------------- Garde-fous

    [Fact]
    public void Un_seul_appel_a_la_fois_par_sejour()
    {
        Assert.Equal(RuleCode.CallInProgress,
            Refusal(() => CallLimits.EnsureCanStart(recentAttempts: 0, hasOngoingCallForStay: true)));
    }

    [Fact]
    public void Au_plus_5_tentatives_en_10_minutes()
    {
        CallLimits.EnsureCanStart(recentAttempts: 4, hasOngoingCallForStay: false);

        Assert.Equal(RuleCode.TooManyCalls,
            Refusal(() => CallLimits.EnsureCanStart(recentAttempts: 5, hasOngoingCallForStay: false)));
    }
}
