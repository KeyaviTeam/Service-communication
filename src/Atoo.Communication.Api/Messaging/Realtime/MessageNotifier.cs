using Atoo.Communication.Api.Messaging.Api;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Realtime;
using Microsoft.AspNetCore.SignalR;

namespace Atoo.Communication.Api.Messaging.Realtime;

/// <summary>Noms des événements de messages, tels que les applications les écoutent.</summary>
public static class MessageEvents
{
    public const string Received = "MessageReceived";
    public const string Read = "ConversationRead";
}

public sealed record MessageReceivedEvent(Guid ConversationId, MessageView Message);

/// <summary>L'autre côté a lu jusqu'à ce message (« Vu »).</summary>
public sealed record ConversationReadEvent(Guid ConversationId, Guid LastReadMessageId);

/// <summary>Prévenir les applications ouvertes. Interface pour enregistrer au lieu d'envoyer, dans les tests.</summary>
public interface IMessageNotifier
{
    /// <summary>Un nouveau message : les deux côtés le reçoivent (collègues et autres appareils compris).</summary>
    Task ReceivedAsync(Conversation conversation, Message message);

    /// <summary>Un côté a lu : on le dit à l'autre.</summary>
    Task ReadAsync(Conversation conversation, ConversationSide reader, Guid lastReadMessageId);
}

/// <summary>
/// Envoi par SignalR. Comme pour les appels, une notification perdue ne casse
/// rien : les applications relisent les messages par l'API à l'ouverture.
/// </summary>
public sealed class SignalRMessageNotifier(IHubContext<CommunicationHub> hub) : IMessageNotifier
{
    public Task ReceivedAsync(Conversation conversation, Message message) =>
        Task.WhenAll(
            // Chaque côté reçoit SA vue du message (le voyageur ne voit pas qui a répondu).
            SendAsync(conversation, conversation.RequesterSide, MessageEvents.Received,
                new MessageReceivedEvent(conversation.Id, MessageView.For(message, conversation.RequesterSide))),
            SendAsync(conversation, conversation.TeamSide, MessageEvents.Received,
                new MessageReceivedEvent(conversation.Id, MessageView.For(message, conversation.TeamSide))));

    public Task ReadAsync(Conversation conversation, ConversationSide reader, Guid lastReadMessageId)
    {
        var otherSide = reader == conversation.RequesterSide ? conversation.TeamSide : conversation.RequesterSide;
        return SendAsync(conversation, otherSide, MessageEvents.Read, new ConversationReadEvent(conversation.Id, lastReadMessageId));
    }

    private Task SendAsync(Conversation conversation, ConversationSide side, string eventName, object payload) =>
        hub.Clients.Group(GroupOf(conversation, side)).SendAsync(eventName, payload);

    /// <summary>Le groupe SignalR d'un côté de cette conversation.</summary>
    internal static string GroupOf(Conversation conversation, ConversationSide side) => side switch
    {
        ConversationSide.Guest => HubGroups.Guest(conversation.GuestId!.Value),
        ConversationSide.Hotel => HubGroups.HotelMessages(conversation.EstablishmentId!.Value),
        ConversationSide.Atoo => HubGroups.AtooSupport,
        _ => throw new ArgumentOutOfRangeException(nameof(side), side, "Côté inconnu."),
    };
}
