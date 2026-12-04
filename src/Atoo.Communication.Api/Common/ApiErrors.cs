using System.Text.Json;
using System.Text.Json.Serialization;

namespace Atoo.Communication.Api.Common;

/// <summary>
/// Le corps d'erreur commun à tous les services d'Atoo et à l'ancien backend
/// (règle R6), que les applications savent déjà lire.
/// </summary>
/// <param name="Code">Le contrat avec les applications : majuscules, stable.</param>
/// <param name="Message">En français, à afficher tel quel ; ne jamais l'analyser.</param>
/// <param name="Path">Chemin de la requête, sans la chaîne de requête.</param>
/// <param name="Reason">Variante d'un code ; <c>null</c> le plus souvent.</param>
/// <param name="RemainingAttempts">Essais restants d'une saisie de code ; toujours <c>null</c> ici.</param>
/// <param name="Errors">Erreurs champ par champ, pour <c>VALIDATION_ERROR</c> ; <c>null</c> sinon.</param>
public sealed record ErrorBody(
    string Timestamp, int Status, string Code, string Message, string Path, string TraceId,
    string? Reason, int? RemainingAttempts, IReadOnlyList<FieldError>? Errors);

/// <summary>Une erreur rattachée à un champ du formulaire.</summary>
public sealed record FieldError(string Field, string Message);

/// <summary>Codes communs à tous les services, repris de l'ancien backend.</summary>
public static class CommonCodes
{
    public const string TokenInvalid = "TOKEN_INVALID";
    public const string TokenExpired = "TOKEN_EXPIRED";
    public const string ForbiddenActorType = "FORBIDDEN_ACTOR_TYPE";
    public const string EstablishmentAccessDenied = "ESTABLISHMENT_ACCESS_DENIED";
    public const string InsufficientPermission = "INSUFFICIENT_PERMISSION";
    public const string NotFound = "NOT_FOUND";
    public const string MethodNotAllowed = "METHOD_NOT_ALLOWED";
    public const string UnsupportedMediaType = "UNSUPPORTED_MEDIA_TYPE";
    public const string InvalidRequestBody = "INVALID_REQUEST_BODY";
    public const string PayloadTooLarge = "PAYLOAD_TOO_LARGE";
    public const string InternalError = "INTERNAL_ERROR";

    /// <summary>Propre aux nouveaux services : l'en-tête <c>X-Establishment-Id</c> manque.</summary>
    public const string EstablishmentRequired = "ESTABLISHMENT_REQUIRED";
}

/// <summary>Écrit toutes les réponses d'erreur du service, au format commun.</summary>
public static partial class ApiErrors
{
    /// <summary>Code posé par l'authentification ou l'autorisation, lu à l'écriture du 401/403.</summary>
    private const string RefusalKey = "atoo:refusal-code";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Les champs vides restent présents (à null), comme dans l'ancien backend.
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>Retient pourquoi la requête sera refusée (code commun seulement, jamais de détail technique).</summary>
    public static void SetRefusal(HttpContext http, string code) => http.Items[RefusalKey] = code;

    public static async Task WriteAsync(
        HttpContext http, int status, string code, string message,
        string? reason = null, IReadOnlyList<FieldError>? errors = null)
    {
        var body = new ErrorBody(
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            status, code, message, http.Request.Path.Value ?? "/", TraceIds.Of(http), reason, RemainingAttempts: null, errors);

        // Une erreur ne doit jamais être gardée en cache (proxy, navigateur).
        http.Response.StatusCode = status;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.ContentType = "application/json; charset=utf-8";
        await http.Response.WriteAsync(JsonSerializer.Serialize(body, Json), http.RequestAborted);
    }

    /// <summary>
    /// Donne un corps aux réponses qui n'en ont pas : refus d'accès, route
    /// inconnue, méthode ou format refusés, corps illisible.
    /// </summary>
    public static Task WriteForStatusAsync(HttpContext http)
    {
        var status = http.Response.StatusCode;
        var refusal = http.Items[RefusalKey] as string;
        var (code, message) = status switch
        {
            401 when refusal == CommonCodes.TokenExpired => (refusal, "Session expirée : reconnectez-vous."),
            401 => (CommonCodes.TokenInvalid, "Authentification requise."),
            // Le message ne dit pas quel accès il faudrait : ce serait décrire
            // l'installation à qui n'a rien à y faire.
            403 when refusal == CommonCodes.EstablishmentRequired =>
                (refusal, "Indiquez l'hôtel concerné (en-tête X-Establishment-Id)."),
            403 when refusal == CommonCodes.EstablishmentAccessDenied => (refusal, "Vous n'avez pas accès à cet hôtel."),
            403 when refusal == CommonCodes.InsufficientPermission => (refusal, "Vous n'avez pas la permission de faire cela."),
            403 => (CommonCodes.ForbiddenActorType, "Ce jeton n'a pas accès à cette ressource."),
            404 => (CommonCodes.NotFound, "Ressource introuvable."),
            405 => (CommonCodes.MethodNotAllowed, "Méthode non autorisée sur cette ressource."),
            413 => (CommonCodes.PayloadTooLarge, "Requête trop volumineuse."),
            415 => (CommonCodes.UnsupportedMediaType, "Format non pris en charge : envoyez du JSON."),
            400 => (CommonCodes.InvalidRequestBody, "Corps de requête illisible."),
            >= 500 => (CommonCodes.InternalError, "Une erreur interne est survenue."),
            _ => ("HTTP_" + status, "La requête n'a pas abouti."),
        };
        // Chaque refus laisse une ligne de journal (avec l'identifiant de trace,
        // porté par le contexte de la requête) : un ticket de support doit
        // pouvoir être relié à ce qui s'est passé. Les 500 sont déjà
        // journalisées, avec l'exception, par ApiExceptionHandler.
        var logger = http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Atoo.Communication.Api.Errors");
        if (status < 500 && logger.IsEnabled(LogLevel.Information))
        {
            LogRefused(logger, status, code, http.Request.Path);
        }
        return WriteAsync(http, status, code, message);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Refus {Status} {Code} sur {Path}")]
    private static partial void LogRefused(ILogger logger, int status, string code, PathString path);
}
