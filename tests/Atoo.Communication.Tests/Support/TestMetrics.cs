using System.Diagnostics.Metrics;
using Atoo.Communication.Api.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace Atoo.Communication.Tests.Support;

/// <summary>Des métriques isolées pour un test, et de quoi lire ce qu'elles ont compté.</summary>
public sealed class TestMetrics : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();

    public TestMetrics() => Metrics = new CommunicationMetrics(Meters);

    public IMeterFactory Meters => _services.GetRequiredService<IMeterFactory>();

    public CommunicationMetrics Metrics { get; }

    /// <summary>Écoute un compteur de <see cref="CommunicationMetrics"/> (par exemple <c>atoo.calls.missed</c>).</summary>
    public static MetricCollector<long> Collect(IServiceProvider services, string instrument) =>
        new(services.GetRequiredService<IMeterFactory>(), CommunicationMetrics.MeterName, instrument);

    public MetricCollector<long> Collect(string instrument) => Collect(_services, instrument);

    public void Dispose() => _services.Dispose();
}
