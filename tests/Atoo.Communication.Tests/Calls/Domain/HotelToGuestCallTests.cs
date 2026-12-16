using Atoo.Communication.Api.Calls.Domain;
using static Atoo.Communication.Tests.Calls.Domain.Given;

namespace Atoo.Communication.Tests.Calls.Domain;

/// <summary>
/// La réception rappelle le voyageur dans l'appli (« Appeler dans l'appli »
/// sur un appel à rappeler) : docs/contrat-appels.md, section 9.
/// </summary>
public sealed class HotelToGuestCallTests
{
    private static GuestCall MissedCall() => GuestCall.MissedWithNoOneOnDuty(Stay(), ReceptionLine(), Guest, Now);

    private static (GuestCall Missed, GuestCall Callback) CallBackByAwa()
    {
        var missed = MissedCall();
        var callback = GuestCall.CallBack(missed, Stay(), Awa, "Hôtel Ivoire", Now.AddMinutes(5));
        return (missed, callback);
    }

    // ------------------------------------------------------------- Lancement

    [Fact]
    public void Calling_back_rings_the_guest_and_claims_the_callback()
    {
        var (missed, callback) = CallBackByAwa();

        Assert.Equal(CallDirection.HotelToGuest, callback.Direction);
        Assert.Equal(CallStatus.Ringing, callback.Status);
        Assert.Equal(Guest, callback.CallerId);
        Assert.Equal(Awa, callback.PlacedBy);
        Assert.Equal(missed.Id, callback.CallbackOfCallId);
        Assert.Equal("Hôtel Ivoire", callback.HotelName);
        Assert.Equal(Now.AddMinutes(5) + GuestCall.HotelToGuestRingTimeout, callback.RingDeadline);
        Assert.Empty(callback.Rings);

        // Le rappel est pris en charge, mais pas encore fait : il reste dans la liste.
        Assert.Equal(Awa, missed.CallbackClaimedBy);
        Assert.Null(missed.CallbackDoneAt);
    }

    [Fact]
    public void A_callback_claimed_by_a_colleague_cannot_be_called_by_someone_else()
    {
        var missed = MissedCall();
        missed.ClaimCallback(Brice, Now);

        Assert.Equal(RuleCode.CallbackAlreadyClaimed, Refusal(() => GuestCall.CallBack(missed, Stay(), Awa, null, Now)));
    }

    [Fact]
    public void Only_a_call_waiting_for_a_callback_can_be_called_back()
    {
        var answered = RingingCall();
        answered.Answer(Awa, Now);
        var done = MissedCall();
        done.CompleteCallback(Awa, Now);

        Assert.Equal(RuleCode.CallbackNotAvailable, Refusal(() => GuestCall.CallBack(answered, Stay(), Awa, null, Now)));
        Assert.Equal(RuleCode.CallbackNotAvailable, Refusal(() => GuestCall.CallBack(done, Stay(), Awa, null, Now)));
    }

    [Fact]
    public void An_unanswered_callback_is_not_itself_a_call_to_return()
    {
        var (_, callback) = CallBackByAwa();
        callback.AdvanceRinging([], TimeSpan.Zero, callback.RingDeadline);

        Assert.Equal(CallStatus.Missed, callback.Status);
        Assert.Equal(RuleCode.CallbackNotAvailable, Refusal(() => callback.ClaimCallback(Awa, Now)));
    }

    [Fact]
    public void The_stay_must_be_the_one_of_the_call_being_returned()
    {
        var missed = MissedCall();
        var otherStay = Stay() with { Reference = "ATOO-2026-0099" };
        var otherHotel = Stay() with { EstablishmentId = OtherHotel };

        Assert.Throws<ArgumentException>(() => GuestCall.CallBack(missed, otherStay, Awa, null, Now));
        Assert.ThrowsAny<ArgumentException>(() => GuestCall.CallBack(missed, otherHotel, Awa, null, Now));
    }

    [Fact]
    public void A_very_long_hotel_name_is_cut()
    {
        var callback = GuestCall.CallBack(MissedCall(), Stay(), Awa, new string('x', 500), Now);

        Assert.Equal(GuestCall.HotelNameMaxLength, callback.HotelName!.Length);
    }

    // ------------------------------------------------------------- Le voyageur

    [Fact]
    public void The_guest_answers_and_the_caller_is_on_the_line()
    {
        var (_, callback) = CallBackByAwa();
        var at = Now.AddMinutes(5).AddSeconds(8);

        callback.AnswerByGuest(Guest, at);
        callback.AnswerByGuest(Guest, at.AddSeconds(1)); // renvoyé par un réseau instable

        Assert.Equal(CallStatus.Answered, callback.Status);
        Assert.Equal(at, callback.AnsweredAt);
        Assert.Equal(Awa, callback.AnsweredBy);
    }

    [Fact]
    public void Another_guest_learns_nothing_about_the_callback()
    {
        var (_, callback) = CallBackByAwa();
        var stranger = Guid.NewGuid();

        Assert.Equal(RuleCode.CallNotFound, Refusal(() => callback.AnswerByGuest(stranger, Now)));
        Assert.Equal(RuleCode.CallNotFound, Refusal(() => callback.DeclineByGuest(stranger, Now)));
    }

    [Fact]
    public void A_guest_cannot_answer_his_own_call_to_the_hotel()
    {
        var call = RingingCall();

        Assert.Equal(RuleCode.CallNotFound, Refusal(() => call.AnswerByGuest(Guest, Now)));
        Assert.Equal(RuleCode.CallNotFound, Refusal(() => call.DeclineByGuest(Guest, Now)));
    }

    [Fact]
    public void The_guest_declines_once_and_the_call_ends_without_answer()
    {
        var (_, callback) = CallBackByAwa();

        Assert.True(callback.DeclineByGuest(Guest, Now.AddMinutes(5)));
        Assert.False(callback.DeclineByGuest(Guest, Now.AddMinutes(5)));
        Assert.Equal(CallStatus.Missed, callback.Status);
        Assert.Equal(RuleCode.CallNotRinging, Refusal(() => callback.AnswerByGuest(Guest, Now.AddMinutes(6))));
    }

    [Fact]
    public void Hanging_up_a_ringing_callback_declines_it()
    {
        var (_, callback) = CallBackByAwa();

        callback.HangUpByCaller(Guest, Now.AddMinutes(5));

        Assert.Equal(CallStatus.Missed, callback.Status);
    }

    [Fact]
    public void Either_side_can_hang_up_a_conversation()
    {
        var (_, byGuest) = CallBackByAwa();
        byGuest.AnswerByGuest(Guest, Now);
        byGuest.HangUpByCaller(Guest, Now.AddMinutes(1));

        var (_, byStaff) = CallBackByAwa();
        byStaff.AnswerByGuest(Guest, Now);
        byStaff.HangUpByStaff(Awa, Now.AddMinutes(1));

        Assert.Equal(CallEndReason.CallerHungUp, byGuest.EndReason);
        Assert.Equal(CallEndReason.StaffHungUp, byStaff.EndReason);
    }

    // ------------------------------------------------------------- L'employé

    [Fact]
    public void The_caller_can_give_up_before_the_guest_answers()
    {
        var (_, callback) = CallBackByAwa();

        callback.HangUpByStaff(Awa, Now.AddMinutes(5));

        Assert.Equal(CallStatus.Cancelled, callback.Status);
    }

    [Fact]
    public void A_colleague_cannot_cut_someone_else_s_callback()
    {
        var (_, ringing) = CallBackByAwa();
        var (_, answered) = CallBackByAwa();
        answered.AnswerByGuest(Guest, Now);

        Assert.Equal(RuleCode.NotCallParticipant, Refusal(() => ringing.HangUpByStaff(Brice, Now)));
        Assert.Equal(RuleCode.NotCallParticipant, Refusal(() => answered.HangUpByStaff(Brice, Now)));
        Assert.Equal(CallStatus.Ringing, ringing.Status);
    }

    [Fact]
    public void Staff_ring_gestures_do_not_apply_to_a_callback()
    {
        var (_, callback) = CallBackByAwa();

        Assert.Equal(RuleCode.NotARingTarget, Refusal(() => callback.Answer(Awa, Now)));
        Assert.Equal(RuleCode.NotARingTarget, Refusal(() => callback.Decline(Awa, Now)));
    }

    // ------------------------------------------------------------- Délai

    [Fact]
    public void Without_answer_the_callback_is_missed_at_the_deadline_with_no_backup_and_no_agent()
    {
        var (_, callback) = CallBackByAwa();

        Assert.Equal(RingAdvance.None, callback.AdvanceRinging([Chef], TimeSpan.FromSeconds(20), callback.RingDeadline.AddSeconds(-1), agentTakesOver: true));
        Assert.Equal(RingAdvance.Missed, callback.AdvanceRinging([Chef], TimeSpan.FromSeconds(20), callback.RingDeadline, agentTakesOver: true));
        Assert.Equal(CallStatus.Missed, callback.Status);
        Assert.Empty(callback.Rings);
        Assert.False(callback.AnsweredByAgent);
    }

    // ------------------------------------------------------------- Limites

    [Fact]
    public void Callbacks_are_limited_and_never_overlap_another_call()
    {
        CallLimits.EnsureCanCallBack(CallLimits.MaxCallbacksPerWindow - 1, hasOngoingCallForStay: false);

        Assert.Equal(RuleCode.TooManyCalls, Refusal(() => CallLimits.EnsureCanCallBack(CallLimits.MaxCallbacksPerWindow, false)));
        Assert.Equal(RuleCode.CallInProgress, Refusal(() => CallLimits.EnsureCanCallBack(0, hasOngoingCallForStay: true)));
    }
}
