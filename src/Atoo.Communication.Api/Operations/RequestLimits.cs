using System.Globalization;
using System.Threading.RateLimiting;
using Atoo.Communication.Api.Security;
using Microsoft.AspNetCore.RateLimiting;

namespace Atoo.Communication.Api.Operations;

/// <summary>Section de configuration <c>Atoo:RateLimit</c>.</summary>
public sealed class RequestLimitOptions
{
    public const string SectionName = "Atoo:RateLimit";

    /// <summary>
    /// Requêtes par minute et par compte, en régime continu. Une appli normale
    /// en fait quelques-unes : le temps réel la prévient, elle n'interroge pas
    /// le serveur en boucle. 120 laisse une large marge.
    /// </summary>
    public int PermitsPerMinute { get; set; } = 120;

    /// <summary>Rafale permise d'un coup (ouverture d'un écran qui charge plusieurs listes).</summary>
    public int Burst { get; set; } = 60;

    /// <summary>
    /// Requêtes sans jeton valide, par adresse IP. Elles n'obtiennent qu'un
    /// refus : la limite freine juste celui qui essaie des jetons en rafale.
    /// </summary>
    public int AnonymousPermitsPerMinute { get; set; } = 30;
}

/// <summary>
/// Limite générale de requêtes, par compte. Elle s'ajoute aux règles métier
/// (20 messages par minute, un appel à la fois) et protège le reste :
/// une appli boguée qui tourne en boucle, ou un compte utilisé pour saturer.
/// </summary>
/// <remarks>
/// Le compte est lu dans le jeton DÉJÀ VÉRIFIÉ (l'authentification passe
/// avant) : changer le <c>sub</c> d'un jeton ne donne pas un nouveau quota,
/// puisque le jeton serait refusé. Les sondes de santé ne sont jamais limitées.
/// </remarks>
public static class RequestLimits
{
    public static IServiceCollection AddRequestLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(RequestLimitOptions.SectionName).Get<RequestLimitOptions>() ?? new RequestLimitOptions();
        if (options.PermitsPerMinute < 1 || options.Burst < 1 || options.AnonymousPermitsPerMinute < 1)
        {
            throw new InvalidOperationException($"{RequestLimitOptions.SectionName} : les limites doivent être positives.");
        }

        services.AddRateLimiter(limiter =>
        {
            limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http => Partition(http, options));
            limiter.OnRejected = RejectAsync;
        });
        return services;
    }

    private static RateLimitPartition<string> Partition(HttpContext http, RequestLimitOptions options)
    {
        if (http.Request.Path.StartsWithSegments("/health"))
        {
            return RateLimitPartition.GetNoLimiter("health");
        }

        // Seau de jetons : se remplit d'un permis à intervalle régulier,
        // jusqu'à la rafale permise. Pas de file d'attente : au-delà, refus net.
        if (CallerIdentity.SubjectId(http.User) is { } account)
        {
            return RateLimitPartition.GetTokenBucketLimiter($"account:{account}", _ =>
                Bucket(options.Burst, options.PermitsPerMinute));
        }

        var address = http.Connection.RemoteIpAddress?.ToString() ?? "inconnue";
        return RateLimitPartition.GetTokenBucketLimiter($"anonymous:{address}", _ =>
            Bucket(options.AnonymousPermitsPerMinute, options.AnonymousPermitsPerMinute));
    }

    private static TokenBucketRateLimiterOptions Bucket(int capacity, int perMinute) => new()
    {
        TokenLimit = capacity,
        TokensPerPeriod = perMinute,
        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true,
    };

    /// <summary>Même format que les autres refus : <c>problem+json</c> avec un code stable.</summary>
    private static async ValueTask RejectAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        var http = context.HttpContext;
        http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
        }

        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails =
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Trop de requêtes : patientez quelques secondes.",
                Extensions = { ["code"] = RuleProblemHandler.CodeOf(RuleCode.TooManyRequests) },
            },
        });
    }
}
