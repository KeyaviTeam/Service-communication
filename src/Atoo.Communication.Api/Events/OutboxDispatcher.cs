using System.Runtime.ExceptionServices;
using System.Text;

using Atoo.Communication.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Atoo.Communication.Api.Events;

/// <summary>
/// Envoie un lot de messages de l'outbox sur un canal RabbitMQ à
/// confirmations, et note le résultat de chacun. Appelé en boucle par
/// <see cref="OutboxPublisher"/>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Plusieurs instances du service.</b> Les lignes du lot sont verrouillées
/// (<c>FOR UPDATE SKIP LOCKED</c>) : deux instances ne prennent jamais le même
/// message, et aucune n'attend l'autre.
/// </para>
/// <para>
/// <b>Confirmé = reçu.</b> Un message n'est marqué envoyé qu'après la
/// confirmation de RabbitMQ (<c>publisher confirms</c>). Avec <c>mandatory</c>,
/// un message qu'aucune file n'attend est rendu, donc compté en échec : il
/// ne disparaît pas en silence.
/// </para>
/// </remarks>
public sealed partial class OutboxDispatcher(
    CommunicationDbContext db,
    TimeProvider clock,
    ILogger<OutboxDispatcher> logger)
{
    public const int BatchSize = 20;

    /// <summary>Les messages envoyés sont gardés une semaine (enquête, rejeu à la main), puis effacés.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    /// <returns>Le nombre de messages pris dans ce lot (envoyés ou en échec).</returns>
    /// <exception cref="Exception">La connexion à RabbitMQ est cassée : l'appelant doit la refaire.</exception>
    public async Task<int> PublishBatchAsync(IChannel channel, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var batch = await db.Outbox.FromSql($"""
            SELECT * FROM outbox_events
            WHERE published_at IS NULL AND (next_attempt_at IS NULL OR next_attempt_at <= {now})
            ORDER BY created_at
            LIMIT {BatchSize}
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);

        Exception? broken = null;
        foreach (var message in batch)
        {
            try
            {
                await SendAsync(channel, message, ct);
                message.MarkPublished(clock.GetUtcNow());
                LogPublished(logger, message.Type, message.MessageId);
            }
            catch (PublishException refused)
            {
                // Refus de RabbitMQ pour CE message (aucune file, refus du
                // courtier) : il sera réessayé plus tard, les autres partent.
                var reason = refused.IsReturn ? "aucune file ne l'attend" : "refusé par RabbitMQ";
                Fail(message, reason);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Connexion cassée : inutile d'essayer les suivants.
                Fail(message, $"{error.GetType().Name} : {error.Message}");
                broken = error;
                break;
            }
        }

        // Même si l'arrêt du service est demandé : ce qui est parti doit être
        // noté, sinon il repartirait (en double) au prochain démarrage.
        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);

        if (broken is not null)
        {
            ExceptionDispatchInfo.Throw(broken);
        }
        return batch.Count;
    }

    /// <summary>Efface les messages envoyés depuis plus de <see cref="Retention"/>.</summary>
    public Task<int> PurgeAsync(CancellationToken ct)
    {
        var limit = clock.GetUtcNow() - Retention;
        return db.Outbox.Where(m => m.PublishedAt != null && m.PublishedAt < limit).ExecuteDeleteAsync(ct);
    }

    private void Fail(OutboxMessage message, string reason)
    {
        message.MarkFailed(reason, clock.GetUtcNow());
        LogFailed(logger, message.Type, message.MessageId, message.Attempts, reason);
    }

    /// <summary>Propriétés AMQP de la règle commune ; l'attente de la confirmation est faite par le client.</summary>
    private static async Task SendAsync(IChannel channel, OutboxMessage message, CancellationToken ct)
    {
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            ContentEncoding = "utf-8",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = message.MessageId.ToString(),
            Type = message.Type,
            CorrelationId = message.CorrelationId,
        };
        await channel.BasicPublishAsync(
            message.Exchange, message.RoutingKey, mandatory: true, properties, Encoding.UTF8.GetBytes(message.Payload), ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Message {Type} {MessageId} envoyé.")]
    private static partial void LogPublished(ILogger logger, string type, Guid messageId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Message {Type} {MessageId} non envoyé (essai {Attempts}) : {Reason}. Nouvel essai plus tard.")]
    private static partial void LogFailed(ILogger logger, string type, Guid messageId, int attempts, string reason);
}
