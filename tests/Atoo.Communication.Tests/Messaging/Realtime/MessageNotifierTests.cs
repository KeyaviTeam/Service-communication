using Atoo.Communication.Api.Calls.Domain;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Messaging.Realtime;
using Atoo.Communication.Api.Realtime;
using Microsoft.AspNetCore.SignalR;

namespace Atoo.Communication.Tests.Messaging.Realtime;

/// <summary>
/// Le temps réel des messages : chaque côté reçoit SA vue, dans SON groupe,
/// et jamais un groupe qui n'est pas le sien.
/// </summary>
public sealed class MessageNotifierTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid GuestId = Guid.NewGuid();
    private static readonly Guid HotelId = Guid.NewGuid();
    private static readonly Guid EmployeeId = Guid.NewGuid();

    private readonly RecordingHub _hub = new();

    private static Conversation Stay() => Conversation.ForStay(
        new StayContext("ATOO-2026-000123", HotelId, "Mariam Koné", "204",
            DateOnly.FromDateTime(Now.UtcDateTime), DateOnly.FromDateTime(Now.UtcDateTime).AddDays(2), true, TimeZoneInfo.Utc),
        GuestId, Now);

    [Fact]
    public async Task Un_message_part_au_voyageur_et_aux_employes_de_l_hotel_chacun_avec_sa_vue()
    {
        var conversation = Stay();
        var reply = conversation.Post(ConversationSide.Hotel, EmployeeId, "Bonjour", Guid.NewGuid(), null, Now);

        await new SignalRMessageNotifier(_hub).ReceivedAsync(conversation, reply);

        Assert.Equal(2, _hub.Sent.Count);
        Assert.All(_hub.Sent, s => Assert.Equal(MessageEvents.Received, s.Method));
        var toGuest = (MessageReceivedEvent)Assert.Single(_hub.Sent, s => s.Group == HubGroups.Guest(GuestId)).Payload;
        var toHotel = (MessageReceivedEvent)Assert.Single(_hub.Sent, s => s.Group == HubGroups.HotelMessages(HotelId)).Payload;
        Assert.Null(toGuest.Message.AuthorId);   // le voyageur ne sait pas QUI a répondu
        Assert.False(toGuest.Message.IsMine);
        Assert.Equal(EmployeeId, toHotel.Message.AuthorId);
        Assert.True(toHotel.Message.IsMine);
    }

    [Fact]
    public async Task Le_Vu_ne_part_qu_a_l_autre_cote()
    {
        var conversation = Stay();
        var messageId = Guid.NewGuid();

        await new SignalRMessageNotifier(_hub).ReadAsync(conversation, ConversationSide.Hotel, messageId);

        var sent = Assert.Single(_hub.Sent);
        Assert.Equal(HubGroups.Guest(GuestId), sent.Group);
        Assert.Equal(MessageEvents.Read, sent.Method);
        Assert.Equal(messageId, ((ConversationReadEvent)sent.Payload).LastReadMessageId);
    }

    [Fact]
    public void Le_support_d_un_hotel_va_a_ses_employes_et_aux_agents_ATOO()
    {
        var conversation = Conversation.ForHotelSupport(HotelId, Now);

        Assert.Equal(HubGroups.HotelMessages(HotelId), SignalRMessageNotifier.GroupOf(conversation, ConversationSide.Hotel));
        Assert.Equal(HubGroups.AtooSupport, SignalRMessageNotifier.GroupOf(conversation, ConversationSide.Atoo));
    }

    /// <summary>Un faux hub qui note chaque envoi : groupe, événement, contenu.</summary>
    private sealed class RecordingHub : IHubContext<CommunicationHub>
    {
        public sealed record Sending(string Group, string Method, object Payload);

        public List<Sending> Sent { get; } = [];

        public IHubClients Clients => new RecordingClients(this);
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingClients(RecordingHub hub) : IHubClients
    {
        public IClientProxy Group(string groupName) => new Proxy(hub, groupName);

        public IClientProxy All => throw Forbidden();
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => throw Forbidden();
        public IClientProxy Client(string connectionId) => throw Forbidden();
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => throw Forbidden();
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => throw Forbidden();
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => throw Forbidden();
        public IClientProxy User(string userId) => throw Forbidden();
        public IClientProxy Users(IReadOnlyList<string> userIds) => throw Forbidden();

        // Seul l'envoi à UN groupe nommé est permis : jamais de diffusion large.
        private static NotSupportedException Forbidden() => new("Envoi hors d'un groupe nommé.");

        private sealed class Proxy(RecordingHub hub, string group) : IClientProxy
        {
            public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
            {
                hub.Sent.Add(new RecordingHub.Sending(group, method, Assert.Single(args)!));
                return Task.CompletedTask;
            }
        }
    }
}
