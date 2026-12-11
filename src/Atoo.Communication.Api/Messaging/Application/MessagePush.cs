using Atoo.Communication.Api.Events;
using Atoo.Communication.Api.Messaging.Domain;
using Atoo.Communication.Api.Persistence;

namespace Atoo.Communication.Api.Messaging.Application;

/// <summary>
/// « Un message attend ce côté » : de quoi envoyer une notification push à
/// un téléphone dont l'application est fermée (contrat des messages, §5).
/// </summary>
/// <param name="RecipientSide">Qui doit être prévenu : le voyageur, l'hôtel ou ATOO.</param>
/// <param name="Preview">Début du message (80 caractères), pour la notification.</param>
/// <param name="GuestName">Nom du voyageur, pour le titre côté hôtel.</param>
/// <param name="Reference">Réservation concernée, pour ouvrir la bonne conversation.</param>
public sealed record MessagePushEvent(
    Guid ConversationId,
    Guid MessageId,
    ConversationKind Kind,
    ConversationSide RecipientSide,
    Guid? GuestId,
    Guid? HotelId,
    string Preview,
    string? GuestName = null,
    string? Reference = null);

/// <summary>
/// Remet l'événement au service Notification, qui détient les téléphones
/// (jetons Expo) et les appareils Business.
/// </summary>
public interface IMessagePush
{
    Task PublishAsync(MessagePushEvent pushEvent, CancellationToken cancellationToken);
}

/// <summary>
/// Écrit la commande <c>notification.send</c> dans l'outbox ; l'envoi à
/// RabbitMQ se fait ensuite, en tâche de fond (<see cref="OutboxPublisher"/>).
/// </summary>
/// <remarks>
/// Le message est déjà enregistré quand on arrive ici : si l'écriture du push
/// échoue, le message reste envoyé (il sera lu dans l'application), seule la
/// notification manque. On ne fait donc pas échouer l'envoi du message pour ça.
/// </remarks>
public sealed partial class OutboxMessagePush(
    CommunicationDbContext db,
    TimeProvider clock,
    ILogger<OutboxMessagePush> logger) : IMessagePush
{
    public async Task PublishAsync(MessagePushEvent pushEvent, CancellationToken cancellationToken)
    {
        var command = PushCommands.ForMessage(pushEvent, clock.GetUtcNow());
        if (command is null)
        {
            return;
        }

        try
        {
            db.Outbox.Add(command);
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Jamais le texte ni l'aperçu dans les journaux : ce sont des données personnelles.
            db.Entry(command).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
            LogFailed(logger, pushEvent.ConversationId, pushEvent.RecipientSide, error.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Push non enregistré : conversation {ConversationId}, côté {Side} ({Error}).")]
    private static partial void LogFailed(ILogger logger, Guid conversationId, ConversationSide side, string error);
}
