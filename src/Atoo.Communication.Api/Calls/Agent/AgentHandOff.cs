using System.Globalization;
using System.Text;
using System.Text.Json;
using Atoo.Communication.Api.Calls.Application;
using Atoo.Communication.Api.Calls.Domain;
using Microsoft.Extensions.Options;

namespace Atoo.Communication.Api.Calls.Agent;

/// <summary>
/// Passe un appel au réceptionniste virtuel : décide s'il doit le prendre,
/// prépare sa fiche (métadonnées de l'agent) et l'envoie dans la salle.
/// </summary>
/// <remarks>
/// <para>
/// <b>Rien ne casse sans lui.</b> Interrupteur général fermé, hôtel qui n'a
/// pas activé l'option, LiveKit injoignable : l'appel suit le chemin
/// d'avant (sonnerie, ou appel manqué à rappeler).
/// </para>
/// <para>
/// <b>Une seule fiche pour tous les hôtels.</b> L'agent est le même partout ;
/// ce qui change d'un hôtel à l'autre lui est donné ici, à chaque appel :
/// la fiche publique d'Hébergement, la carte de Services du séjour, et les
/// infos libres écrites par l'hôtel dans Business.
/// </para>
/// </remarks>
public sealed partial class AgentHandOff(
    ReceptionistSettingsService settings,
    IAgentDispatcher dispatcher,
    IHotelDirectory hotels,
    IStayServicesClient stayServices,
    IOptions<ReceptionistAgentOptions> options,
    ILogger<AgentHandOff> logger)
{
    /// <summary>Taille maximale de la fiche envoyée à l'agent (LiveKit accepte bien plus ; l'agent lit mieux court).</summary>
    public const int HotelInfoMaxLength = 12_000;

    /// <summary>Lignes de carte gardées au plus : une carte immense ne noie pas le reste de la fiche.</summary>
    private const int MenuMaxLines = 80;
    private const int RoomsMax = 15;
    private const int AmenitiesMax = 20;

    /// <summary>Le réglage de l'hôtel si l'option est utilisable et activée ; sinon <c>null</c> (chemin d'avant).</summary>
    public async Task<VirtualReceptionist?> ActiveForAsync(Guid hotelId, CancellationToken ct)
    {
        if (!options.Value.IsUsable)
        {
            return null;
        }
        var receptionist = await settings.FindAsync(hotelId, ct);
        return receptionist is { Enabled: true } ? receptionist : null;
    }

    /// <summary>
    /// Envoie l'agent dans la salle de l'appel. Faux si LiveKit ne l'a pas
    /// accepté : à l'appelant de reprendre le chemin d'avant.
    /// </summary>
    public async Task<bool> TrySendAsync(GuestCall call, StayContext stay, string notes, CancellationToken ct)
    {
        try
        {
            var metadata = await MetadataAsync(call, stay, notes, ct);
            await dispatcher.DispatchAsync(call.Id.ToString(), options.Value.AgentName, metadata, ct);
            return true;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            var kind = error.GetType().Name;
            LogDispatchFailed(logger, call.Id, kind);
            return false;
        }
    }

    /// <summary>
    /// Ferme la salle de l'appel (raccroché, durée dépassée, décroché par un
    /// employé à la dernière seconde). Sans erreur : un échec ne doit jamais
    /// faire échouer le raccroché du voyageur. LiveKit ferme de toute façon
    /// une salle vide après quelques secondes.
    /// </summary>
    public async Task CloseRoomAsync(GuestCall call)
    {
        if (!options.Value.Enabled)
        {
            return;
        }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.OutboundTimeoutSeconds));
            await dispatcher.DeleteRoomAsync(call.Id.ToString(), timeout.Token);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            var kind = error.GetType().Name;
            LogCloseFailed(logger, call.Id, kind);
        }
    }

    /// <summary>
    /// Métadonnées de l'agent : les clés lues par ses instructions
    /// (<c>{{metadata.hotelName}}</c>…, voir docs/receptionniste-virtuel).
    /// </summary>
    internal async Task<string> MetadataAsync(GuestCall call, StayContext stay, string notes, CancellationToken ct)
    {
        // Les deux lectures partent en même temps ; chacune a son délai court
        // et rend « rien » en cas d'échec : l'agent répond avec ce qu'il a.
        var factsTask = hotels.FindAsync(call.EstablishmentId, ct);
        var menuTask = stayServices.MenuAsync(call.EstablishmentId, ct);
        var facts = await factsTask;
        var menu = await menuTask;

        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["hotelName"] = facts?.Name ?? string.Empty,
            ["guestName"] = call.CallerName,
            ["roomNumber"] = call.RoomNumber ?? string.Empty,
            ["stayDates"] = string.Create(CultureInfo.InvariantCulture, $"{stay.CheckIn:yyyy-MM-dd} → {stay.CheckOut:yyyy-MM-dd}"),
            ["hotelInfo"] = HotelInfo(facts, menu, notes),
        });
    }

    /// <summary>
    /// La fiche en texte simple, par rubriques. Seules les informations
    /// réellement connues y figurent : une rubrique vide est omise, pour que
    /// l'agent dise « je ne sais pas » plutôt que d'inventer.
    /// </summary>
    internal static string HotelInfo(HotelFacts? facts, IReadOnlyList<MenuLine> menu, string notes)
    {
        var text = new StringBuilder();
        if (facts is not null)
        {
            text.AppendLine("# Hôtel");
            Line(text, "Adresse", Join(Join(facts.Address, facts.City), facts.Country));
            Line(text, "Arrivée à partir de", facts.CheckInTime);
            Line(text, "Départ avant", facts.CheckOutTime);
            if (!string.IsNullOrWhiteSpace(facts.NightStartTime) && !string.IsNullOrWhiteSpace(facts.NightEndTime))
            {
                Line(text, "Nuitée (une nuit, prix à part)", $"de {facts.NightStartTime.Trim()} à {facts.NightEndTime.Trim()} le lendemain");
            }
            Line(text, "Téléphone de la réception", facts.ReceptionPhone);
            Line(text, "Présentation", Shorten(facts.Description, 600));
            Rooms(text, facts.Rooms);
        }

        if (menu.Count > 0)
        {
            text.AppendLine().AppendLine("# Services de l'hôtel");
            foreach (var group in menu.Take(MenuMaxLines).GroupBy(m => m.Category))
            {
                text.Append("## ").AppendLine(group.Key);
                foreach (var item in group)
                {
                    text.Append("- ").Append(item.Name);
                    if (item.Price is { } price && item.PriceKind != "FREE")
                    {
                        text.Append(CultureInfo.InvariantCulture, $" : {price:0.##} FCFA");
                    }
                    else if (item.PriceKind == "FREE")
                    {
                        text.Append(" : offert");
                    }
                    if (!string.IsNullOrWhiteSpace(item.AvailableFrom) && !string.IsNullOrWhiteSpace(item.AvailableTo))
                    {
                        text.Append(CultureInfo.InvariantCulture, $" ({item.AvailableFrom}–{item.AvailableTo})");
                    }
                    if (!string.IsNullOrWhiteSpace(item.Description))
                    {
                        text.Append(" — ").Append(Shorten(item.Description, 160));
                    }
                    text.AppendLine();
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(notes))
        {
            text.AppendLine().AppendLine("# Infos de l'hôtel").AppendLine(notes.Trim());
        }

        var info = text.ToString().Trim();
        return info.Length <= HotelInfoMaxLength ? info : info[..HotelInfoMaxLength];
    }

    /// <summary>
    /// Les catégories de chambres : prix, capacité, équipements. Pour répondre
    /// « qu'y a-t-il dans ma chambre ? » ou « combien coûte une suite ? ».
    /// Pas de disponibilité : l'agent ne réserve pas.
    /// </summary>
    private static void Rooms(StringBuilder text, IReadOnlyList<RoomFacts>? rooms)
    {
        if (rooms is not { Count: > 0 })
        {
            return;
        }
        text.AppendLine().AppendLine("# Chambres (prix indicatifs ; l'agent ne réserve pas)");
        foreach (var room in rooms.Take(RoomsMax))
        {
            text.Append("## ").AppendLine(room.Name.Trim());
            Line(text, "Nuitée", Price(room.NightlyPrice));
            Line(text, "Séjour, par jour", Price(room.StayPrice));
            Line(text, "Semaine", Price(room.WeeklyPrice));
            Line(text, "Mois", Price(room.MonthlyPrice));
            Line(text, "Minimum", room.MinNights is > 1 ? $"{room.MinNights} nuits" : null);
            var people = room.Adults is > 0
                ? room.Children is > 0 ? $"{room.Adults} adultes et {room.Children} enfants" : $"{room.Adults} adultes"
                : null;
            Line(text, "Capacité", people);
            Line(text, "Surface", room.SurfaceM2 is > 0 ? string.Create(CultureInfo.InvariantCulture, $"{room.SurfaceM2:0.##} m²") : null);
            Line(text, "Équipements", room.Amenities.Count > 0 ? string.Join(", ", room.Amenities.Take(AmenitiesMax).Select(a => a.Trim())) : null);
            Line(text, "Présentation", Shorten(room.Description, 200));
        }
    }

    private static string? Price(decimal? price) =>
        price is > 0 ? string.Create(CultureInfo.InvariantCulture, $"{price:0.##} FCFA") : null;

    private static void Line(StringBuilder text, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            text.Append(label).Append(" : ").AppendLine(value.Trim());
        }
    }

    private static string? Join(string? first, string? second) =>
        string.Join(", ", new[] { first, second }.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim())) is { Length: > 0 } joined
            ? joined
            : null;

    private static string? Shorten(string? value, int max) =>
        value is null ? null : value.Length <= max ? value.Trim() : value[..max].TrimEnd() + "…";

    [LoggerMessage(Level = LogLevel.Warning, Message = "Réceptionniste : agent non envoyé pour l'appel {CallId} ({Error}) ; chemin d'avant.")]
    private static partial void LogDispatchFailed(ILogger logger, Guid callId, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Réceptionniste : salle de l'appel {CallId} non fermée ({Error}) ; LiveKit la fermera vide.")]
    private static partial void LogCloseFailed(ILogger logger, Guid callId, string error);
}
