using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Realtime;
using Microsoft.AspNetCore.SignalR;

namespace Atoo.Communication.Api.Calls.Realtime;

/// <summary>
/// Prévenir les applications de ce qui arrive à un appel. Interface pour
/// pouvoir, dans les tests, enregistrer les notifications au lieu de les envoyer.
/// </summary>
public interface ICallNotifier
{
    /// <summary>Faire sonner ces postes.</summary>
    Task RingAsync(GuestCall guestCall, string lineName, IEnumerable<Guid> employees);

    /// <summary>Arrêter la sonnerie sur ces postes (décroché ailleurs, annulé, manqué).</summary>
    Task StopRingingAsync(GuestCall guestCall, IEnumerable<Guid> employees);

    /// <summary>Dire au voyageur que la réception a décroché.</summary>
    Task AnsweredAsync(GuestCall guestCall);

    /// <summary>Dire aux deux côtés que l'appel est fini (ou ne sonne plus, pour le voyageur).</summary>
    Task EndedAsync(GuestCall guestCall);

    /// <summary>Signaler un nouvel appel à rappeler aux membres de la ligne.</summary>
    Task MissedAsync(GuestCall guestCall, IEnumerable<Guid> lineMembers);
}

/// <summary>
/// Envoi par SignalR.
/// </summary>
/// <remarks>
/// Une notification perdue (application fermée, réseau coupé) ne casse rien :
/// l'état fait foi en base, et les applications le relisent par l'API à
/// l'ouverture. Le temps réel accélère, il ne remplace pas.
/// </remarks>
public sealed class SignalRCallNotifier(IHubContext<CommunicationHub> hub) : ICallNotifier
{
    public Task RingAsync(GuestCall guestCall, string lineName, IEnumerable<Guid> employees) =>
        hub.Clients.Groups(EmployeeGroups(guestCall, employees)).SendAsync(CallEvents.Ringing, new RingingEvent(
            guestCall.Id, lineName, guestCall.CallerName, guestCall.RoomNumber, guestCall.ReservationReference, guestCall.RingDeadline));

    public Task StopRingingAsync(GuestCall guestCall, IEnumerable<Guid> employees) =>
        hub.Clients.Groups(EmployeeGroups(guestCall, employees)).SendAsync(CallEvents.StopRinging, State(guestCall));

    public Task AnsweredAsync(GuestCall guestCall) =>
        hub.Clients.Group(HubGroups.Guest(guestCall.CallerId)).SendAsync(CallEvents.Answered, State(guestCall));

    public Task EndedAsync(GuestCall guestCall)
    {
        var groups = new List<string> { HubGroups.Guest(guestCall.CallerId) };
        if (guestCall.AnsweredBy is { } employee)
        {
            groups.Add(HubGroups.Employee(guestCall.EstablishmentId, employee));
        }
        return hub.Clients.Groups(groups).SendAsync(CallEvents.Ended, State(guestCall));
    }

    public Task MissedAsync(GuestCall guestCall, IEnumerable<Guid> lineMembers) =>
        hub.Clients.Groups(EmployeeGroups(guestCall, lineMembers)).SendAsync(CallEvents.Missed, State(guestCall));

    /// <summary>Les employés, connectés au temps réel pour l'hôtel de l'appel (pas un autre où ils travaillent aussi).</summary>
    private static List<string> EmployeeGroups(GuestCall guestCall, IEnumerable<Guid> employees) =>
        [.. employees.Distinct().Select(employee => HubGroups.Employee(guestCall.EstablishmentId, employee))];

    private static CallStateEvent State(GuestCall guestCall) => new(guestCall.Id, guestCall.Status);
}
