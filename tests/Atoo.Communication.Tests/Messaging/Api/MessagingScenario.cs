using System.Net;
using System.Net.Http.Json;
using Atoo.Communication.Api.Messaging.Api;
using Atoo.Communication.Api.Security;
using Atoo.Communication.Tests.Calls.Api;
using Atoo.Communication.Tests.Support;

namespace Atoo.Communication.Tests.Messaging.Api;

/// <summary>
/// Les acteurs d'une conversation, prêts à l'emploi : un hôtel, ses
/// employés (permission <c>messages.reply</c>), ses voyageurs, et des agents ATOO.
/// </summary>
internal sealed class MessagingScenario(CallsApi api)
{
    public const string Prefix = MessageEndpoints.Prefix;

    private readonly HotelScenario _hotel = new(api);

    public Guid HotelId => _hotel.HotelId;

    /// <summary>Un employé de CET hôtel qui peut répondre aux messages.</summary>
    public HttpClient Staff(Guid? employeeId = null, string[]? permissions = null) => api.ClientFor(TestTokens.Employee(
        HotelId.ToString(), permissions ?? [AtooPermissions.MessagesReply], subject: (employeeId ?? Guid.NewGuid()).ToString()));

    /// <summary>Un agent ATOO du back-office (rôle atoo-admin) : admis au support.</summary>
    public HttpClient Agent(Guid? agentId = null) => api.ClientFor(TestTokens.AtooAgent((agentId ?? Guid.NewGuid()).ToString()));

    /// <summary>Un voyageur avec une réservation dans cet hôtel (arrivée aujourd'hui, départ dans 2 jours).</summary>
    public Task<(Guid GuestId, string Reference, HttpClient Client)> GuestAsync(int arrivalInDays = 0) => _hotel.GuestAsync(api.Clock.GetUtcNow(), arrivalInDays);

    /// <summary>La réservation du dernier voyageur créé.</summary>
    public Guid LastReservationId => _hotel.LastReservationId;

    /// <summary>Le voyageur ouvre la conversation de son séjour.</summary>
    public static async Task<ConversationView> OpenStayAsync(HttpClient guest, string reference)
    {
        var response = await guest.GetAsync($"{Prefix}/client/stays/{reference}/conversation");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<ConversationView>();
    }

    /// <summary>Envoie un message, avec un identifiant d'envoi neuf si aucun n'est donné.</summary>
    public static Task<HttpResponseMessage> PostAsync(
        HttpClient author, string side, Guid conversationId, string text, Guid? clientMessageId = null, string? reservationReference = null) =>
        author.PostAsJsonAsync(
            $"{Prefix}/{side}/conversations/{conversationId}/messages",
            new PostMessageRequest(clientMessageId ?? Guid.NewGuid(), text, reservationReference));

    /// <summary>Envoie un message qui DOIT être accepté, et le renvoie.</summary>
    public static async Task<MessageView> SendAsync(HttpClient author, string side, Guid conversationId, string text)
    {
        var response = await PostAsync(author, side, conversationId, text);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.ReadAsync<PostedMessageView>()).Message;
    }

    public static async Task<List<ConversationView>> ListAsync(HttpClient reader, string path)
    {
        var response = await reader.GetAsync($"{Prefix}/{path}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<List<ConversationView>>();
    }

    public static async Task<MessagePageView> PageAsync(HttpClient reader, string side, Guid conversationId, Guid? before = null)
    {
        var response = await reader.GetAsync(
            $"{Prefix}/{side}/conversations/{conversationId}/messages" + (before is null ? "" : $"?before={before}"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<MessagePageView>();
    }
}
