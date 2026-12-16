
namespace Atoo.Communication.Tests.Common;

/// <summary>
/// Les codes d'erreur sont un contrat lu par d'autres applications et
/// d'autres langages : ils ne doivent jamais changer par accident.
/// </summary>
public sealed class ProblemCodeTests
{
    /// <summary>Copie de docs/contrat-appels.md §7 et docs/contrat-messages.md §8.</summary>
    public static TheoryData<RuleCode, string, int> Contract => new()
    {
        { RuleCode.NoOneOnDuty, "NO_ONE_ON_DUTY", 409 },
        { RuleCode.OutsideContactWindow, "OUTSIDE_CONTACT_WINDOW", 403 },
        { RuleCode.NoGuestLine, "NO_GUEST_LINE", 409 },
        { RuleCode.CallInProgress, "CALL_IN_PROGRESS", 409 },
        { RuleCode.TooManyCalls, "TOO_MANY_CALLS", 429 },
        { RuleCode.CallAlreadyAnswered, "CALL_ALREADY_ANSWERED", 409 },
        { RuleCode.CallNotRinging, "CALL_NOT_RINGING", 409 },
        { RuleCode.CallNotAnswered, "CALL_NOT_ANSWERED", 409 },
        { RuleCode.NotARingTarget, "NOT_A_RING_TARGET", 403 },
        { RuleCode.NotCallParticipant, "NOT_CALL_PARTICIPANT", 403 },
        { RuleCode.DeviceNotAuthorized, "DEVICE_NOT_AUTHORIZED", 403 },
        { RuleCode.DutyNotActive, "DUTY_NOT_ACTIVE", 409 },
        { RuleCode.CallbackNotAvailable, "CALLBACK_NOT_AVAILABLE", 409 },
        { RuleCode.CallbackAlreadyClaimed, "CALLBACK_ALREADY_CLAIMED", 409 },
        { RuleCode.InvalidLineSettings, "INVALID_LINE_SETTINGS", 400 },
        { RuleCode.InvalidReceptionistSettings, "INVALID_RECEPTIONIST_SETTINGS", 400 },
        { RuleCode.InvalidRequest, "INVALID_REQUEST", 400 },
        { RuleCode.GuestWithoutApp, "GUEST_WITHOUT_APP", 409 },
        { RuleCode.StayNotFound, "STAY_NOT_FOUND", 404 },
        { RuleCode.CallNotFound, "CALL_NOT_FOUND", 404 },
        { RuleCode.LineNotFound, "LINE_NOT_FOUND", 404 },
        { RuleCode.DeviceNotFound, "DEVICE_NOT_FOUND", 404 },

        // Messages : docs/contrat-messages.md, section 8.
        { RuleCode.ConversationNotFound, "CONVERSATION_NOT_FOUND", 404 },
        { RuleCode.ConversationClosed, "CONVERSATION_CLOSED", 409 },
        { RuleCode.MessageTooLong, "MESSAGE_TOO_LONG", 400 },
        { RuleCode.MessageEmpty, "MESSAGE_EMPTY", 400 },
        { RuleCode.TooManyMessages, "TOO_MANY_MESSAGES", 429 },
        { RuleCode.ApiRateLimitExceeded, "API_RATE_LIMIT_EXCEEDED", 429 },
    };

    [Theory]
    [MemberData(nameof(Contract))]
    public void Chaque_regle_a_son_code_et_son_statut_HTTP(RuleCode rule, string code, int status)
    {
        Assert.Equal(code, ApiExceptionHandler.CodeOf(rule));
        Assert.Equal(status, ApiExceptionHandler.StatusOf(rule));
    }

    [Fact]
    public void Aucune_regle_n_est_oubliee_dans_le_contrat()
    {
        // Ajouter une règle sans la documenter (ni lui donner un statut) fait échouer ce test.
        var documented = Contract.Select(row => (RuleCode)row[0]).ToHashSet();
        Assert.Equal(Enum.GetValues<RuleCode>().ToHashSet(), documented);
    }
}
