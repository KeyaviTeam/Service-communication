using System.Net;
using System.Net.Http.Json;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Tests.Calls.Api;
using Atoo.Communication.Tests.Messaging.Api;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Operations;

/// <summary>
/// Les chiffres métier comptent ce qui s'est vraiment passé, une fois, et
/// sans identifier personne.
/// </summary>
[Collection(PostgresTestGroup.Name)]
public sealed class BusinessMetricsTests : IDisposable
{
    private const string Prefix = CallEndpoints.Prefix;

    private readonly CallsApi _api;
    private readonly HotelScenario _hotel;

    public BusinessMetricsTests(PostgresFixture database)
    {
        _api = new CallsApi(database);
        _hotel = new HotelScenario(_api);
    }

    public void Dispose() => _api.Dispose();

    private static long Total(Microsoft.Extensions.Diagnostics.Metrics.Testing.MetricCollector<long> collector) =>
        collector.GetMeasurementSnapshot().Sum(m => m.Value);

    [Fact]
    public async Task Un_appel_decroche_compte_un_lance_et_un_decroche()
    {
        using var started = TestMetrics.Collect(_api.Services, "atoo.calls.started");
        using var answered = TestMetrics.Collect(_api.Services, "atoo.calls.answered");
        using var missed = TestMetrics.Collect(_api.Services, "atoo.calls.missed");
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa]);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());

        var call = await (await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null)).ReadAsync<StartedCallView>();
        using var staff = _hotel.Staff(awa);
        Assert.Equal(HttpStatusCode.OK, (await staff.PostAsync($"{Prefix}/hotel/calls/{call.Call.Id}/answer", null)).StatusCode);

        Assert.Equal(1, Total(started));
        Assert.Equal(1, Total(answered));
        Assert.Equal(0, Total(missed));
    }

    [Fact]
    public async Task Un_appel_sans_reponse_compte_un_manque()
    {
        // La base est partagée entre les tests : d'abord, laisser le minuteur
        // clore les appels que d'autres tests ont laissés sonner.
        for (var pass = 0; pass < 2; pass++)
        {
            _api.Clock.Advance(TimeSpan.FromMinutes(10));
            await _api.RunTimersAsync();
        }
        using var missed = TestMetrics.Collect(_api.Services, "atoo.calls.missed");
        var awa = Guid.NewGuid();
        await _hotel.CreateLineAsync("Réception", isGuestEntry: true, [awa], ringTimeoutSeconds: 20);
        await _hotel.OnDutyAsync(awa);
        var (_, reference, guest) = await _hotel.GuestAsync(_api.Clock.GetUtcNow());
        await guest.PostAsync($"{Prefix}/client/stays/{reference}/calls", null);

        _api.Clock.Advance(TimeSpan.FromSeconds(21));
        await _api.RunTimersAsync();
        await _api.RunTimersAsync(); // un second passage ne recompte pas

        Assert.Equal(1, Total(missed));
    }

    [Fact]
    public async Task Un_message_est_compte_par_type_et_par_cote_un_renvoi_ne_compte_pas()
    {
        using var sent = TestMetrics.Collect(_api.Services, "atoo.messages.sent");
        var scenario = new MessagingScenario(_api);
        var (_, reference, guest) = await scenario.GuestAsync();
        var conversation = await MessagingScenario.OpenStayAsync(guest, reference);
        var clientMessageId = Guid.NewGuid();

        await MessagingScenario.PostAsync(guest, "client", conversation.Id, "Bonjour", clientMessageId);
        await MessagingScenario.PostAsync(guest, "client", conversation.Id, "Bonjour", clientMessageId); // renvoi réseau

        var measurement = Assert.Single(sent.GetMeasurementSnapshot());
        Assert.Equal(1, measurement.Value);
        Assert.Equal("Stay", measurement.Tags["kind"]);
        Assert.Equal("Guest", measurement.Tags["side"]);
        // Rien qui identifie quelqu'un : seulement le type et le côté.
        Assert.Equal(["kind", "side"], measurement.Tags.Keys.Order());
    }
}
