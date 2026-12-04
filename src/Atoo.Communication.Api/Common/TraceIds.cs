using System.Text.RegularExpressions;

namespace Atoo.Communication.Api.Common;

/// <summary>
/// L'identifiant de trace d'une requête (règle commune R7) : repris de
/// l'en-tête <c>X-Trace-Id</c> s'il est fourni, sinon créé ; renvoyé dans la
/// réponse, écrit dans chaque journal, et recopié plus tard dans le
/// <c>correlationId</c> des messages publiés.
/// </summary>
/// <remarks>
/// Plus strict que l'ancien backend : l'en-tête vient du client, il finit
/// dans les journaux. Un identifiant trop long ou avec des caractères
/// inattendus (retours à la ligne pour fabriquer de fausses lignes de
/// journal, par exemple) est remplacé par un neuf, sans erreur.
/// </remarks>
public static partial class TraceIds
{
    public const string Header = "X-Trace-Id";
    private const string ItemKey = "atoo:trace-id";

    /// <summary>L'identifiant de la requête ; créé au premier appel s'il manque.</summary>
    public static string Of(HttpContext http)
    {
        if (http.Items[ItemKey] is string known)
        {
            return known;
        }
        var received = http.Request.Headers[Header];
        var traceId = received.Count == 1 && Allowed().IsMatch(received[0]!) ? received[0]! : Guid.NewGuid().ToString();
        http.Items[ItemKey] = traceId;
        return traceId;
    }

    /// <summary>Lettres, chiffres, « . _ : - », 64 caractères au plus (un UUID, « essai-1 »…).</summary>
    [GeneratedRegex("^[A-Za-z0-9._:-]{1,64}$")]
    private static partial Regex Allowed();
}

/// <summary>
/// Premier maillon de la chaîne : fixe l'identifiant de trace, le renvoie
/// dans l'en-tête de la réponse et l'attache à tous les journaux de la requête.
/// </summary>
public sealed class TraceIdMiddleware(RequestDelegate next, ILogger<TraceIdMiddleware> logger)
{
    private static readonly Func<ILogger, string, IDisposable?> TraceScope =
        LoggerMessage.DefineScope<string>("X-Trace-Id {AtooTraceId}");

    public async Task InvokeAsync(HttpContext http)
    {
        var traceId = TraceIds.Of(http);
        http.Response.OnStarting(() =>
        {
            http.Response.Headers[TraceIds.Header] = traceId;
            return Task.CompletedTask;
        });

        // « AtooTraceId » et non « TraceId » : ASP.NET écrit déjà un TraceId à
        // lui (W3C, interne au service), qu'il ne faut pas confondre avec
        // l'identifiant partagé entre les services d'Atoo.
        using (TraceScope(logger, traceId))
        {
            await next(http);
        }
    }
}
