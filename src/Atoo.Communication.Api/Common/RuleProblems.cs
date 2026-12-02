using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Diagnostics;

namespace Atoo.Communication.Api.Common;

/// <summary>
/// Traduit une règle métier refusée en réponse <c>application/problem+json</c>
/// avec un <c>code</c> stable (contrat, §7), que n'importe quel langage sait lire.
/// </summary>
/// <remarks>
/// Seules les <see cref="RuleException"/> sont traduites, et leur message
/// est écrit pour être montré. Toute autre exception reste une 500 sans
/// détail : on ne renvoie jamais un message technique au client.
/// </remarks>
public sealed partial class RuleProblemHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not RuleException rule)
        {
            return false;
        }

        httpContext.Response.StatusCode = StatusOf(rule.Code);
        return await problems.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails =
            {
                Status = httpContext.Response.StatusCode,
                Title = rule.Message,
                Extensions = { ["code"] = CodeOf(rule.Code) },
            },
        });
    }

    /// <summary><c>NoOneOnDuty</c> → <c>NO_ONE_ON_DUTY</c> : le nom de l'énumération fait le contrat.</summary>
    public static string CodeOf(RuleCode code) => WordStart().Replace(code.ToString(), "_").ToUpperInvariant();

    public static int StatusOf(RuleCode code) => code switch
    {
        RuleCode.InvalidRequest
            or RuleCode.InvalidLineSettings
            or RuleCode.MessageTooLong
            or RuleCode.MessageEmpty => StatusCodes.Status400BadRequest,

        RuleCode.OutsideContactWindow
            or RuleCode.NotARingTarget
            or RuleCode.NotCallParticipant
            or RuleCode.DeviceNotAuthorized => StatusCodes.Status403Forbidden,

        RuleCode.StayNotFound
            or RuleCode.CallNotFound
            or RuleCode.LineNotFound
            or RuleCode.DeviceNotFound
            or RuleCode.ConversationNotFound => StatusCodes.Status404NotFound,

        RuleCode.NoOneOnDuty
            or RuleCode.NoGuestLine
            or RuleCode.CallInProgress
            or RuleCode.CallAlreadyAnswered
            or RuleCode.CallNotRinging
            or RuleCode.CallNotAnswered
            or RuleCode.DutyNotActive
            or RuleCode.CallbackNotAvailable
            or RuleCode.CallbackAlreadyClaimed
            or RuleCode.ConversationClosed => StatusCodes.Status409Conflict,

        RuleCode.TooManyCalls or RuleCode.TooManyMessages or RuleCode.TooManyRequests => StatusCodes.Status429TooManyRequests,
        RuleCode.ReservationServiceUnavailable => StatusCodes.Status503ServiceUnavailable,

        // Un code ajouté sans statut : un test le signale avant la mise en ligne.
        _ => StatusCodes.Status500InternalServerError,
    };

    // Début d'un mot : une majuscule après une minuscule (No|One), ou une
    // majuscule seule suivie d'un mot (Not|A|Ring). Le test du contrat fige
    // la liste complète : renommer un membre ne change pas un code en silence.
    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex WordStart();
}
