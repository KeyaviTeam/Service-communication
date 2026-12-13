using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Api.Calls.Agent;

/// <summary>Ce que la fiche publique d'Hébergement dit de l'hôtel.</summary>
public sealed record HotelFacts(
    string Name,
    string? Address,
    string? City,
    string? CheckInTime,
    string? CheckOutTime,
    string? ReceptionPhone,
    string? Description,
    string? Country = null,
    string? NightStartTime = null,
    string? NightEndTime = null,
    IReadOnlyList<RoomFacts>? Rooms = null);

/// <summary>
/// Une catégorie de chambres de la fiche publique. Volontairement sans le
/// nombre de chambres libres : l'agent ne réserve pas et ne doit rien promettre.
/// </summary>
/// <param name="NightlyPrice">Nuitée : une nuit, aux horaires de nuit.</param>
/// <param name="StayPrice">Séjour : prix par jour, aux heures d'arrivée et de départ.</param>
public sealed record RoomFacts(
    string Name,
    string? Description,
    decimal? SurfaceM2,
    int? Adults,
    int? Children,
    decimal? NightlyPrice,
    decimal? StayPrice,
    decimal? WeeklyPrice,
    decimal? MonthlyPrice,
    int? MinNights,
    IReadOnlyList<string> Amenities);

/// <summary>Une ligne de la carte des services (Services du séjour).</summary>
public sealed record MenuLine(
    string Category,
    string Name,
    string? Description,
    string PriceKind,
    decimal? Price,
    string? AvailableFrom,
    string? AvailableTo);

/// <summary>Une demande prise par l'agent, à créer dans Services du séjour.</summary>
/// <param name="Category">HOUSEKEEPING, ROOM_SERVICE, ASSISTANCE ou INCIDENT (ce dernier n'est jamais envoyé à Services du séjour).</param>
public sealed record AgentRequest(string Category, string Details);

/// <summary>Fiche publique de l'hôtel. Interface pour une doublure dans les tests.</summary>
public interface IHotelDirectory
{
    /// <summary>La fiche, ou <c>null</c> si Hébergement ne la donne pas (hôtel non publié, service injoignable).</summary>
    Task<HotelFacts?> FindAsync(Guid establishmentId, CancellationToken ct);
}

/// <summary>Carte et demandes dans Services du séjour. Interface pour une doublure dans les tests.</summary>
public interface IStayServicesClient
{
    /// <summary>La carte de l'hôtel ; vide si elle n'est pas lisible (le voyageur garde l'appel).</summary>
    Task<IReadOnlyList<MenuLine>> MenuAsync(Guid establishmentId, CancellationToken ct);

    /// <summary>Crée la demande au nom du voyageur. Vrai si elle est créée (ou l'était déjà).</summary>
    /// <param name="sourceId">Identifiant stable (appel + rang) : un renvoi ne crée pas de doublon.</param>
    Task<bool> SubmitRequestAsync(string reference, Guid guestId, Guid sourceId, AgentRequest request, CancellationToken ct);
}

/// <summary>
/// Lecture anonyme de la fiche publique : <c>GET /api/v1/public/establishments/{id}</c>
/// (la même que voit l'appli). Aucun changement côté Hébergement.
/// </summary>
public sealed partial class HttpHotelDirectory(
    IHttpClientFactory httpClients, IOptions<ReceptionistAgentOptions> options, ILogger<HttpHotelDirectory> logger) : IHotelDirectory
{
    public const string HttpClientName = "hebergement";

    public async Task<HotelFacts?> FindAsync(Guid establishmentId, CancellationToken ct)
    {
        var baseUrl = options.Value.HebergementUrl;
        if (!ReceptionistAgentOptions.IsHttpUrl(baseUrl))
        {
            return null;
        }
        try
        {
            var url = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), $"api/v1/public/establishments/{establishmentId}");
            var fiche = await httpClients.CreateClient(HttpClientName).GetFromJsonAsync<PublicFiche>(url, ct);
            return fiche is null || string.IsNullOrWhiteSpace(fiche.Name)
                ? null
                : new HotelFacts(
                    fiche.Name, fiche.Address, fiche.CityName, fiche.CheckInTime, fiche.CheckOutTime, fiche.ReceptionPhone, fiche.Description,
                    fiche.CountryName, fiche.NightStartTime, fiche.NightEndTime,
                    (fiche.RoomCategories ?? [])
                        .OfType<PublicRoom>()
                        .Where(r => !string.IsNullOrWhiteSpace(r.Name))
                        .Select(r => new RoomFacts(
                            r.Name!, r.Description, r.SurfaceM2, r.CapaciteAdultes, r.CapaciteEnfants,
                            r.NightlyPrice, r.StayPrice, r.WeeklyPrice, r.MonthlyPrice, r.MinNights,
                            (r.Amenities ?? []).OfType<string>().Where(a => !string.IsNullOrWhiteSpace(a)).ToList()))
                        .ToList());
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            // La fiche manque : l'agent répondra avec la carte et les infos libres.
            LogUnavailable(logger, establishmentId, error.GetType().Name);
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Réceptionniste : fiche Hébergement indisponible pour l'hôtel {EstablishmentId} ({Error}).")]
    private static partial void LogUnavailable(ILogger logger, Guid establishmentId, string error);

    private sealed record PublicFiche(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("address")] string? Address,
        [property: JsonPropertyName("cityName")] string? CityName,
        [property: JsonPropertyName("checkInTime")] string? CheckInTime,
        [property: JsonPropertyName("checkOutTime")] string? CheckOutTime,
        [property: JsonPropertyName("receptionPhone")] string? ReceptionPhone,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("countryName")] string? CountryName,
        [property: JsonPropertyName("nightStartTime")] string? NightStartTime,
        [property: JsonPropertyName("nightEndTime")] string? NightEndTime,
        [property: JsonPropertyName("roomCategories")] List<PublicRoom?>? RoomCategories);

    private sealed record PublicRoom(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("description")] string? Description,
        [property: JsonPropertyName("surfaceM2")] decimal? SurfaceM2, // servie en décimal (30.00) : un int faisait échouer toute la fiche
        [property: JsonPropertyName("capaciteAdultes")] int? CapaciteAdultes,
        [property: JsonPropertyName("capaciteEnfants")] int? CapaciteEnfants,
        [property: JsonPropertyName("nightlyPrice")] decimal? NightlyPrice,
        [property: JsonPropertyName("stayPrice")] decimal? StayPrice,
        [property: JsonPropertyName("weeklyPrice")] decimal? WeeklyPrice,
        [property: JsonPropertyName("monthlyPrice")] decimal? MonthlyPrice,
        [property: JsonPropertyName("minNights")] int? MinNights,
        [property: JsonPropertyName("amenities")] List<string?>? Amenities);
}

/// <summary>
/// Routes internes de Services du séjour, avec le jeton du compte de service
/// <c>communication-service</c>. Sans adresse ni compte configurés, la carte
/// est vide et aucune demande n'est créée : elles restent dans le résumé de
/// l'appel, visibles dans Business.
/// </summary>
public sealed partial class HttpStayServicesClient(
    IHttpClientFactory httpClients,
    ServiceAccountTokens tokens,
    IOptions<ReceptionistAgentOptions> options,
    ILogger<HttpStayServicesClient> logger) : IStayServicesClient
{
    public const string HttpClientName = "stay-services";

    private bool IsConfigured => ReceptionistAgentOptions.IsHttpUrl(options.Value.StayServicesUrl) && tokens.IsConfigured;

    public async Task<IReadOnlyList<MenuLine>> MenuAsync(Guid establishmentId, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            return [];
        }
        try
        {
            using var message = await RequestAsync(HttpMethod.Get, $"api/v1/internal/stay-services/establishments/{establishmentId}/menu", null, ct);
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(message, ct);
            ForgetTokenIfRefused(response);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<List<MenuLine>>(ct) ?? [];
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            LogFailed(logger, "carte", error.GetType().Name);
            return [];
        }
    }

    public async Task<bool> SubmitRequestAsync(string reference, Guid guestId, Guid sourceId, AgentRequest request, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            return false;
        }
        try
        {
            var body = new { sourceId, guestId, category = request.Category, message = request.Details };
            using var message = await RequestAsync(HttpMethod.Post, $"api/v1/internal/stay-services/stays/{Uri.EscapeDataString(reference)}/requests", body, ct);
            using var response = await httpClients.CreateClient(HttpClientName).SendAsync(message, ct);
            ForgetTokenIfRefused(response);
            if (!response.IsSuccessStatusCode)
            {
                LogFailed(logger, "demande", ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            LogFailed(logger, "demande", error.GetType().Name);
            return false;
        }
    }

    private async Task<HttpRequestMessage> RequestAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        var message = new HttpRequestMessage(method, new Uri(new Uri(options.Value.StayServicesUrl.TrimEnd('/') + "/"), path));
        if (body is not null)
        {
            message.Content = JsonContent.Create(body);
        }
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await tokens.GetAsync(ct));
        return message;
    }

    private void ForgetTokenIfRefused(HttpResponseMessage response)
    {
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            tokens.Forget();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Réceptionniste : Services du séjour n'a pas répondu pour la {What} ({Error}).")]
    private static partial void LogFailed(ILogger logger, string what, string error);
}
