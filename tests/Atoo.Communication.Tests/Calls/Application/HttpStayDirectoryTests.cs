using System.Net;
using System.Text;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Tests.Support;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Tests.Calls.Application;

/// <summary>
/// Le dialogue avec le service Réservation (Spring). On ne lui fait pas
/// confiance aveuglément : une réponse incohérente ne fait jamais sonner.
/// </summary>
public sealed class HttpStayDirectoryTests
{
    private const string GuestToken = "jeton-du-voyageur";
    private static readonly Guid Hotel = Guid.Parse("0b7e4a52-3f1d-4c69-9a8e-6d2c1b0f5e34");

    /// <summary>Remplace le réseau : répond ce qu'on lui dit et garde la requête reçue.</summary>
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? Received { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Received = request;
            return Task.FromResult(respond(request));
        }
    }

    /// <summary>Métriques partagées par les tests qui ne les lisent pas.</summary>
    private static readonly TestMetrics Unread = new();

    private static (HttpStayDirectory Directory, StubHandler Handler) With(
        Func<HttpRequestMessage, HttpResponseMessage> respond, TestMetrics? metrics = null)
    {
        var handler = new StubHandler(respond);
#pragma warning disable CA2000 // Le client vit le temps du test ; HttpClient libère le handler avec lui.
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://reservation.atoo.test") };
#pragma warning restore CA2000
        var options = Options.Create(new ReservationServiceOptions { BaseUrl = "https://reservation.atoo.test" });
        return (new HttpStayDirectory(http, options, NullLogger<HttpStayDirectory>.Instance, (metrics ?? Unread).Metrics), handler);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string Stay(string reference = "ATOO-42", string status = "CONFIRMED", string? timeZone = "Africa/Abidjan", Guid? hotel = null) =>
        $$"""
        {
          "reference": "{{reference}}",
          "establishmentPublicId": "{{hotel ?? Hotel}}",
          "guestName": "  Mariam Koné ",
          "roomNumber": "204",
          "checkIn": "2026-12-05",
          "checkOut": "2026-12-07",
          "status": "{{status}}",
          "timeZone": {{(timeZone is null ? "null" : $"\"{timeZone}\"")}}
        }
        """;

    private static async Task<RuleCode> FailureAsync(HttpStayDirectory directory, string reference = "ATOO-42") =>
        (await Assert.ThrowsAsync<RuleException>(() => directory.FindForGuestAsync(reference, GuestToken, CancellationToken.None))).Code;

    [Fact]
    public async Task Transmet_le_jeton_du_voyageur_et_lit_le_sejour()
    {
        var (directory, handler) = With(_ => Json(Stay()));

        var stay = await directory.FindForGuestAsync("ATOO-42", GuestToken, CancellationToken.None);

        Assert.Equal("Bearer", handler.Received!.Headers.Authorization!.Scheme);
        Assert.Equal(GuestToken, handler.Received.Headers.Authorization.Parameter);
        Assert.Equal("/api/v1/booking/reservations/ATOO-42", handler.Received.RequestUri!.AbsolutePath);
        Assert.NotNull(stay);
        Assert.Equal(Hotel, stay.EstablishmentId);
        Assert.Equal("Mariam Koné", stay.GuestName);
        Assert.True(stay.IsActive);
        Assert.Equal(new DateOnly(2026, 12, 5), stay.CheckIn);
    }

    [Fact]
    public async Task La_reference_ne_peut_pas_changer_le_chemin_appele()
    {
        var (directory, handler) = With(_ => Json("{}", HttpStatusCode.NotFound));

        await directory.FindForGuestAsync("../../admin", GuestToken, CancellationToken.None);

        Assert.Equal("/api/v1/booking/reservations/..%2F..%2Fadmin", handler.Received!.RequestUri!.AbsolutePath);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Inexistante_ou_a_un_autre_voyageur_meme_reponse(HttpStatusCode status)
    {
        var (directory, _) = With(_ => Json("{}", status));

        Assert.Null(await directory.FindForGuestAsync("ATOO-42", GuestToken, CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task Une_erreur_du_service_est_une_panne_pas_une_absence(HttpStatusCode status)
    {
        var (directory, _) = With(_ => Json("{}", status));

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(directory));
    }

    [Fact]
    public async Task Service_injoignable_ou_trop_lent()
    {
        var (unreachable, _) = With(_ => throw new HttpRequestException("connexion refusée"));
        var (tooSlow, _) = With(_ => throw new TaskCanceledException("délai dépassé"));

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(unreachable));
        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(tooSlow));
    }

    [Fact]
    public async Task Chaque_panne_du_service_Reservation_est_comptee_pas_les_reponses_normales()
    {
        using var metrics = new TestMetrics();
        using var failures = metrics.Collect("atoo.reservation_service.failures");
        var (down, _) = With(_ => throw new HttpRequestException("connexion refusée"), metrics);
        var (notFound, _) = With(_ => new HttpResponseMessage(HttpStatusCode.NotFound), metrics);

        await FailureAsync(down);
        Assert.Null(await notFound.FindForGuestAsync("ATOO-42", GuestToken, CancellationToken.None));

        // Une réservation introuvable est une réponse normale, pas une panne.
        Assert.Equal(1, failures.GetMeasurementSnapshot().Sum(m => m.Value));
    }

    [Theory]
    [InlineData("pas du json")]
    [InlineData("""{ "reference": "ATOO-42", "establishmentPublicId": "pas-un-uuid" }""")]
    public async Task Une_reponse_illisible_est_une_panne(string body)
    {
        var (directory, _) = With(_ => Json(body));

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(directory));
    }

    [Fact]
    public async Task Une_reponse_pour_une_autre_reservation_est_refusee()
    {
        var (directory, _) = With(_ => Json(Stay(reference: "ATOO-99")));

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(directory));
    }

    [Fact]
    public async Task Une_reponse_sans_hotel_est_refusee()
    {
        var (directory, _) = With(_ => Json(Stay(hotel: Guid.Empty)));

        Assert.Equal(RuleCode.ReservationServiceUnavailable, await FailureAsync(directory));
    }

    [Theory]
    [InlineData("CONFIRMED", true)]
    [InlineData("confirmed", true)]
    [InlineData("CANCELLED", false)]
    [InlineData("PENDING", false)]
    [InlineData("", false)]
    public async Task Seule_une_reservation_confirmee_est_active(string status, bool expected)
    {
        var (directory, _) = With(_ => Json(Stay(status: status)));

        var stay = await directory.FindForGuestAsync("ATOO-42", GuestToken, CancellationToken.None);

        Assert.Equal(expected, stay!.IsActive);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Fuseau/Inconnu")]
    public async Task Fuseau_absent_ou_inconnu_Abidjan_par_defaut(string? timeZone)
    {
        var (directory, _) = With(_ => Json(Stay(timeZone: timeZone)));

        var stay = await directory.FindForGuestAsync("ATOO-42", GuestToken, CancellationToken.None);

        Assert.Equal(TimeSpan.Zero, stay!.HotelTimeZone.BaseUtcOffset);
    }
}
