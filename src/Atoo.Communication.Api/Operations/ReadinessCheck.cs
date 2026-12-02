using Atoo.Communication.Api.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Atoo.Communication.Api.Operations;

/// <summary>
/// « Prêt à servir ? » : la base répond. Sans elle, aucun appel ni message ne
/// peut aboutir ; mieux vaut que l'hébergeur arrête d'envoyer du trafic que
/// de laisser chaque requête échouer.
/// </summary>
/// <remarks>
/// Volontairement limité à la base. Le service Réservation et LiveKit n'en
/// font pas partie : s'ils tombent, ce service reste utile (lire ses
/// messages, répondre, raccrocher) et le dit par un code clair
/// (<c>RESERVATION_SERVICE_UNAVAILABLE</c>). Le retirer du trafic pour une
/// panne qui n'est pas la sienne aggraverait la situation.
/// </remarks>
public sealed class ReadinessCheck(CommunicationDbContext db) : IHealthCheck
{
    public const string Tag = "ready";

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            // Aucun détail dans la réponse : la sonde est publique.
            : HealthCheckResult.Unhealthy();
}
