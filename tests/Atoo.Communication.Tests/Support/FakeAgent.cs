using System.Collections.Concurrent;
using Atoo.Communication.Api.Calls.Agent;

namespace Atoo.Communication.Tests.Support;

/// <summary>
/// Doublure de tout ce que le réceptionniste virtuel appelle au-dehors :
/// LiveKit (envoi de l'agent, fermeture de salle), la fiche d'Hébergement et
/// Services du séjour. Aucun appel réseau ; tout est gardé pour vérification.
/// </summary>
public sealed class FakeAgent : IAgentDispatcher, IHotelDirectory, IStayServicesClient
{
    public sealed record Dispatch(string Room, string AgentName, string Metadata);

    public sealed record SubmittedRequest(string Reference, Guid GuestId, Guid SourceId, AgentRequest Request);

    /// <summary>Simule LiveKit injoignable.</summary>
    public bool LiveKitDown { get; set; }

    public HotelFacts? Facts { get; set; } = new("Hôtel du Plateau", "Boulevard de la République", "Abidjan", "14:00", "12:00", null, null);

    public List<MenuLine> Menu { get; } = [new("Restauration", "Petit-déjeuner continental", null, "FIXED", 5000m, "06:30", "10:00")];

    public ConcurrentQueue<Dispatch> Dispatches { get; } = new();
    public ConcurrentQueue<string> DeletedRooms { get; } = new();
    public ConcurrentQueue<SubmittedRequest> Requests { get; } = new();

    public Task DispatchAsync(string room, string agentName, string metadataJson, CancellationToken ct)
    {
        if (LiveKitDown)
        {
            throw new HttpRequestException("LiveKit injoignable (doublure).");
        }
        Dispatches.Enqueue(new Dispatch(room, agentName, metadataJson));
        return Task.CompletedTask;
    }

    public Task DeleteRoomAsync(string room, CancellationToken ct)
    {
        DeletedRooms.Enqueue(room);
        return Task.CompletedTask;
    }

    public Task<HotelFacts?> FindAsync(Guid establishmentId, CancellationToken ct) => Task.FromResult(Facts);

    public Task<IReadOnlyList<MenuLine>> MenuAsync(Guid establishmentId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<MenuLine>>(Menu);

    public Task<bool> SubmitRequestAsync(string reference, Guid guestId, Guid sourceId, AgentRequest request, CancellationToken ct)
    {
        Requests.Enqueue(new SubmittedRequest(reference, guestId, sourceId, request));
        return Task.FromResult(true);
    }
}
