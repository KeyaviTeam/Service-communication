using Atoo.Communication.Api.Messaging.Domain;

namespace Atoo.Communication.Api.Messaging.Application;

/// <summary>
/// « Un message attend ce côté » : de quoi envoyer une notification push à
/// un téléphone dont l'application est fermée (contrat des messages, §5).
/// </summary>
/// <param name="RecipientSide">Qui doit être prévenu : le voyageur, l'hôtel ou ATOO.</param>
/// <param name="Preview">Début du message (80 caractères), pour la notification.</param>
public sealed record MessagePushEvent(
    Guid ConversationId,
    Guid MessageId,
    ConversationKind Kind,
    ConversationSide RecipientSide,
    Guid? GuestId,
    Guid? HotelId,
    string Preview);

/// <summary>
/// Remet l'événement au service qui détient les téléphones (jetons Expo).
/// </summary>
/// <remarks>
/// QUEL service envoie les push dans la nouvelle architecture n'est pas
/// encore décidé (contrat des messages, §7). D'ici là, l'événement est
/// seulement journalisé (<see cref="LogOnlyMessagePush"/>). Brancher le vrai
/// destinataire ne touchera que cette interface.
/// </remarks>
public interface IMessagePush
{
    Task PublishAsync(MessagePushEvent pushEvent, CancellationToken cancellationToken);
}

/// <summary>En attendant la décision : on trace qu'un push AURAIT été envoyé, sans le texte.</summary>
public sealed partial class LogOnlyMessagePush(ILogger<LogOnlyMessagePush> logger) : IMessagePush
{
    public Task PublishAsync(MessagePushEvent pushEvent, CancellationToken cancellationToken)
    {
        // Jamais le texte ni l'aperçu dans les journaux : ce sont des données personnelles.
        LogPush(logger, pushEvent.ConversationId, pushEvent.RecipientSide);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Push à envoyer (destinataire non branché) : conversation {ConversationId}, côté {Side}.")]
    private static partial void LogPush(ILogger logger, Guid conversationId, ConversationSide side);
}
