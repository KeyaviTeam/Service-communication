using Atoo.Communication.Api.Messaging.Domain;

namespace Atoo.Communication.Api.Messaging.Api;

// Ce que l'API renvoie et reçoit. Chaque vue est construite POUR un côté :
// ce que voit le voyageur n'est pas ce que voit l'équipe.

/// <summary>Un message, vu d'un côté de la conversation.</summary>
/// <param name="Side">Au nom de qui il est écrit : voyageur, hôtel ou ATOO.</param>
/// <param name="IsMine">Écrit par mon côté (moi ou un collègue).</param>
/// <param name="AuthorId">
/// Le collègue qui l'a écrit : seulement pour les messages de MON équipe.
/// Le voyageur ne voit jamais qui, chez l'hôtel ou chez ATOO, lui a répondu.
/// </param>
public sealed record MessageView(
    Guid Id,
    ConversationSide Side,
    bool IsMine,
    string Text,
    DateTimeOffset CreatedAt,
    string? ReservationReference,
    Guid? AuthorId)
{
    public static MessageView For(Message message, ConversationSide viewer)
    {
        var isMine = message.AuthorSide == viewer;
        var showAuthor = isMine && viewer != ConversationSide.Guest;
        return new MessageView(
            message.Id, message.AuthorSide, isMine, message.Text, message.CreatedAt,
            message.ReservationReference, showAuthor ? message.AuthorId : null);
    }
}

/// <summary>Une page de messages, du plus récent au plus ancien.</summary>
public sealed record MessagePageView(IReadOnlyList<MessageView> Messages, bool HasMore);

/// <summary>Une conversation, vue d'un côté.</summary>
/// <param name="GuestId">Compte du voyageur : pour l'équipe ATOO seulement (retrouver le client).</param>
/// <param name="ReadByOtherSide">Dernier de MES messages lus par l'autre côté (« Vu »).</param>
/// <param name="IsAwaitingTeam">Le dernier mot est au demandeur : l'équipe doit répondre.</param>
/// <param name="CanWrite">Le côté qui regarde peut-il écrire maintenant ?</param>
/// <param name="WritableUntil">Jusqu'à quand le côté qui regarde peut écrire.</param>
/// <param name="HandledAt">Marquée « traitée » par l'équipe sans réponse (vide pour le demandeur).</param>
public sealed record ConversationView(
    Guid Id,
    ConversationKind Kind,
    string? ReservationReference,
    Guid? EstablishmentId,
    Guid? GuestId,
    string? GuestName,
    bool CanWrite,
    DateTimeOffset? WritableUntil,
    bool IsAwaitingTeam,
    DateTimeOffset? LastMessageAt,
    string? LastMessagePreview,
    int UnreadCount,
    Guid? ReadByOtherSide,
    DateTimeOffset? HandledAt = null)
{
    public static ConversationView For(Conversation conversation, ConversationSide viewer, int unreadCount, DateTimeOffset now) => new(
        conversation.Id,
        conversation.Kind,
        conversation.ReservationReference,
        conversation.EstablishmentId,
        viewer == ConversationSide.Atoo ? conversation.GuestId : null,
        // Le nom du voyageur ne sert qu'à l'équipe (le voyageur connaît le sien).
        viewer == ConversationSide.Guest ? null : conversation.GuestName,
        // Propres au côté : après l'heure de départ, le voyageur ne peut plus
        // écrire, l'hôtel encore (jusqu'à 7 jours après le départ).
        conversation.CanWrite(viewer, now),
        conversation.WritableUntilFor(viewer),
        conversation.IsAwaitingTeam,
        conversation.LastMessageAt,
        conversation.LastMessagePreview,
        unreadCount,
        conversation.ReadByOtherSide(viewer),
        viewer == conversation.RequesterSide ? null : conversation.TeamHandledAt);
}

/// <summary>
/// Envoyer un message. <c>ClientMessageId</c> est choisi par l'application,
/// et renvoyé tel quel en cas de nouvel essai : le message n'est enregistré
/// qu'une fois.
/// </summary>
public sealed record PostMessageRequest(Guid ClientMessageId, string? Text, string? ReservationReference);

/// <summary>« J'ai lu jusqu'à ce message. »</summary>
public sealed record MarkReadRequest(Guid MessageId);

/// <summary>Réponse à l'envoi : le message, et s'il vient d'être créé (faux : renvoi d'un message déjà reçu).</summary>
public sealed record PostedMessageView(MessageView Message, bool Created);
