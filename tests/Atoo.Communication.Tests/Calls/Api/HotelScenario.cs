using System.Net;
using System.Net.Http.Json;
using Atoo.Communication.Api.Calls.Api;
using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Calls.Api;

/// <summary>
/// Un hôtel neuf, configuré PAR L'API comme le ferait Atoo Business : un
/// gérant crée les lignes et les postes, les employés prennent leur service.
/// Chaque test a le sien (identifiants neufs) : aucun test ne dépend d'un autre.
/// </summary>
internal sealed class HotelScenario(CallsApi api)
{
    public const string Prefix = CallEndpoints.Prefix;

    public Guid HotelId { get; } = Guid.NewGuid();

    /// <summary>Le gérant : configure, mais ne décroche pas forcément.</summary>
    public HttpClient Manager => api.ClientFor(TestTokens.Employee(
        HotelId.ToString(), [AtooPermissions.CallsManage, AtooPermissions.CallsAnswer], subject: Guid.NewGuid().ToString()));

    /// <summary>Un réceptionniste de CET hôtel (permission <c>calls.answer</c>).</summary>
    public HttpClient Staff(Guid employeeId) => api.ClientFor(TestTokens.Employee(HotelId.ToString(), subject: employeeId.ToString()));

    public async Task<LineView> CreateLineAsync(string name, bool isGuestEntry, Guid[] members, int ringTimeoutSeconds = 25, Guid? backupLineId = null)
    {
        using var manager = Manager;
        var created = await manager.PostAsJsonAsync($"{Prefix}/hotel/lines", new LineRequest(name, isGuestEntry, ringTimeoutSeconds, backupLineId));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var line = await created.ReadAsync<LineView>();

        var withMembers = await manager.PutAsJsonAsync($"{Prefix}/hotel/lines/{line.Id}/members", new MembersRequest(members));
        Assert.Equal(HttpStatusCode.OK, withMembers.StatusCode);
        return await withMembers.ReadAsync<LineView>();
    }

    public async Task<RegisteredDeviceView> RegisterDeviceAsync(string label = "Poste accueil")
    {
        using var manager = Manager;
        var response = await manager.PostAsJsonAsync($"{Prefix}/hotel/devices", new DeviceRequest(label));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await response.ReadAsync<RegisteredDeviceView>();
    }

    /// <summary>Présente l'identifiant et le secret du poste pour prendre son service.</summary>
    public static Task<HttpResponseMessage> StartDutyAsync(HttpClient staff, Guid? deviceId, string? secret)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"{Prefix}/hotel/duty");
        if (deviceId is not null)
        {
            request.Headers.Add(CallEndpoints.DeviceIdHeader, deviceId.ToString());
        }
        if (secret is not null)
        {
            request.Headers.Add(CallEndpoints.DeviceSecretHeader, secret);
        }
        return staff.SendAsync(request);
    }

    /// <summary>Enregistre un poste pour cet employé et le met de service.</summary>
    public async Task<RegisteredDeviceView> OnDutyAsync(Guid employeeId)
    {
        var device = await RegisterDeviceAsync($"Poste {employeeId.ToString()[..8]}");
        using var staff = Staff(employeeId);
        var response = await StartDutyAsync(staff, device.Device.Id, device.Secret);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return device;
    }

    /// <summary>
    /// Un voyageur avec une réservation confirmée dans cet hôtel, par de vrais
    /// messages d'Hébergement : <c>reservation.confirmed</c>, puis
    /// <c>stay.checked_in</c> (chambre 204) s'il arrive aujourd'hui.
    /// </summary>
    public async Task<(Guid GuestId, string Reference, HttpClient Client)> GuestAsync(DateTimeOffset now, int arrivalInDays = 0)
    {
        var (guestId, reservationId) = (Guid.NewGuid(), Guid.NewGuid());
        var reference = $"ATOO-{Guid.NewGuid():N}"[..20].ToUpperInvariant();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var (checkIn, checkOut) = (today.AddDays(arrivalInDays), today.AddDays(arrivalInDays + 2));

        await api.PublishAsync("reservation.confirmed", TestMessages.Confirmed(reservationId, reference, HotelId, guestId, checkIn, checkOut));
        if (arrivalInDays == 0)
        {
            await api.PublishAsync("stay.checked_in", TestMessages.CheckedIn(reservationId, reference, HotelId, guestId, checkOut, "204"));
        }
        LastReservationId = reservationId;
        return (guestId, reference, api.ClientFor(TestTokens.Client(guestId.ToString())));
    }

    /// <summary>La réservation du dernier voyageur créé (pour lui envoyer d'autres messages).</summary>
    public Guid LastReservationId { get; private set; }
}
