using System.Net;
using System.Text;
using Atoo.Communication.Api.Calls.Agent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Tests.Calls.Domain;

/// <summary>
/// Ce que l'agent sait de l'hôtel : la fiche publique d'Hébergement lue telle
/// qu'elle est servie, puis mise en texte pour ses instructions.
/// </summary>
public sealed class HotelSheetTests
{
    // Extrait de la vraie forme de GET /api/v1/public/establishments/{id} (dev, 2026-12-12).
    // Surface et prix arrivent en décimaux (30.00, 25000.0000) : un champ entier faisait tomber toute la fiche (2026-12-13).
    private const string Fiche = """
        {"publicId":"9465e80c-2b97-4e06-a5d7-b05d8f6d9bfe","name":"Hôtel du Plateau","description":"Au cœur du Plateau.",
         "address":"Boulevard de la République","cityName":"Abidjan","countryName":"Côte d'Ivoire",
         "checkInTime":"12:00","checkOutTime":"12:00","nightStartTime":"20:00","nightEndTime":"10:00",
         "receptionPhone":"+2250700000000","currency":"XOF",
         "roomCategories":[
           {"name":"Luxe","description":"Vue sur la lagune","surfaceM2":30.00,"couchage":1,"capaciteAdultes":2,"capaciteEnfants":0,
            "nightlyPrice":25000.0000,"stayPrice":50000.0000,"weeklyPrice":null,"monthlyPrice":null,"minNights":null,
            "amenities":["Baignoire","Climatisation","Wifi"],"totalRoomCount":20,"availableRoomCount":19},
           {"name":"","nightlyPrice":1},
           null
         ]}
        """;

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private sealed class StubFactory(string body) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new StubHandler(body));
    }

    private static Task<HotelFacts?> ReadAsync(string body) =>
        new HttpHotelDirectory(
            new StubFactory(body),
            Options.Create(new ReceptionistAgentOptions { HebergementUrl = "http://hebergement:8080" }),
            NullLogger<HttpHotelDirectory>.Instance).FindAsync(Guid.NewGuid(), CancellationToken.None);

    [Fact]
    public async Task La_fiche_publique_donne_les_chambres_les_prix_et_les_heures_de_nuitee()
    {
        var facts = await ReadAsync(Fiche);

        Assert.NotNull(facts);
        Assert.Equal("Côte d'Ivoire", facts.Country);
        Assert.Equal("20:00", facts.NightStartTime);
        Assert.Equal("10:00", facts.NightEndTime);
        // Catégorie sans nom et entrée vide écartées.
        var luxe = Assert.Single(facts.Rooms!);
        Assert.Equal("Luxe", luxe.Name);
        Assert.Equal(25000m, luxe.NightlyPrice);
        Assert.Equal(50000m, luxe.StayPrice);
        Assert.Equal(["Baignoire", "Climatisation", "Wifi"], luxe.Amenities);
    }

    [Fact]
    public async Task L_agent_lit_les_chambres_en_clair_sans_les_chambres_libres()
    {
        var facts = await ReadAsync(Fiche);

        var info = AgentHandOff.HotelInfo(facts, [], string.Empty);

        Assert.Contains("Adresse : Boulevard de la République, Abidjan, Côte d'Ivoire", info, StringComparison.Ordinal);
        Assert.Contains("Nuitée (une nuit, prix à part) : de 20:00 à 10:00 le lendemain", info, StringComparison.Ordinal);
        Assert.Contains("## Luxe", info, StringComparison.Ordinal);
        Assert.Contains("Nuitée : 25000 FCFA", info, StringComparison.Ordinal);
        Assert.Contains("Séjour, par jour : 50000 FCFA", info, StringComparison.Ordinal);
        Assert.Contains("Capacité : 2 adultes", info, StringComparison.Ordinal);
        Assert.Contains("Surface : 30 m²", info, StringComparison.Ordinal);
        Assert.Contains("Équipements : Baignoire, Climatisation, Wifi", info, StringComparison.Ordinal);
        // L'agent ne réserve pas : ni stock, ni prix vides.
        Assert.DoesNotContain("19", info, StringComparison.Ordinal);
        Assert.DoesNotContain("Semaine", info, StringComparison.Ordinal);
    }

    [Fact]
    public void Sans_fiche_rien_n_est_invente()
    {
        Assert.Equal(string.Empty, AgentHandOff.HotelInfo(null, [], string.Empty));
    }
}
