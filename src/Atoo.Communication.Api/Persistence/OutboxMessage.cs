using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Atoo.Communication.Api.Persistence;

/// <summary>
/// Un message à publier sur RabbitMQ (règle commune « outbox », guide
/// RabbitMQ d'atoo-infra). Ici : les notifications push (message reçu,
/// appel manqué), écrites juste après le changement qu'elles annoncent ;
/// <see cref="Events.OutboxPublisher"/> les envoie ensuite, même si
/// RabbitMQ était indisponible au moment du changement.
/// </summary>
/// <remarks>
/// Un message peut partir deux fois (le service s'arrête entre l'envoi et
/// l'écriture de <see cref="PublishedAt"/>) : les destinataires écartent
/// les doublons par <c>messageId</c>, comme le service Notification le fait.
/// </remarks>
public sealed class OutboxMessage
{
    /// <summary>Attente maximale entre deux essais d'un message qui échoue.</summary>
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    /// <summary>Longueur gardée du dernier motif d'échec (pour l'exploitation).</summary>
    public const int ErrorMaxLength = 300;

    private OutboxMessage()
    {
    }

    public Guid MessageId { get; private set; }
    public string Exchange { get; private set; } = string.Empty;
    public string RoutingKey { get; private set; } = string.Empty;

    /// <summary>Type du message, recopié dans la propriété AMQP <c>type</c>.</summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>Recopié dans la propriété AMQP <c>correlation_id</c>.</summary>
    public string CorrelationId { get; private set; } = string.Empty;

    /// <summary>L'enveloppe complète, en JSON : c'est exactement ce qui sera envoyé.</summary>
    public string Payload { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary><c>null</c> tant que RabbitMQ n'a pas confirmé la réception.</summary>
    public DateTimeOffset? PublishedAt { get; private set; }

    public int Attempts { get; private set; }

    /// <summary>Après un échec, pas de nouvel essai avant cet instant.</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    public string? LastError { get; private set; }

    public static OutboxMessage Create(
        Guid messageId, string exchange, string routingKey, string type, string correlationId, string payload, DateTimeOffset now) =>
        new()
        {
            MessageId = messageId,
            Exchange = exchange,
            RoutingKey = routingKey,
            Type = type,
            CorrelationId = correlationId,
            Payload = payload,
            CreatedAt = now,
        };

    public void MarkPublished(DateTimeOffset now)
    {
        PublishedAt = now;
        Attempts++;
        NextAttemptAt = null;
        LastError = null;
    }

    /// <summary>
    /// Échec d'envoi : nouvel essai après 2 s, 4 s, 8 s… jusqu'à 5 minutes.
    /// Un message que RabbitMQ refuse toujours ne tourne donc pas en boucle.
    /// </summary>
    public void MarkFailed(string error, DateTimeOffset now)
    {
        Attempts++;
        var delay = TimeSpan.FromSeconds(Math.Pow(2, Math.Min(Attempts, 9)));
        NextAttemptAt = now + (delay < MaxRetryDelay ? delay : MaxRetryDelay);
        LastError = error.Length <= ErrorMaxLength ? error : error[..ErrorMaxLength];
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> message)
    {
        // Même table que celle du guide RabbitMQ d'atoo-infra, plus le type,
        // le correlationId et le suivi des essais.
        message.ToTable("outbox_events", t => t.HasCheckConstraint("ck_outbox_attempts", "attempts >= 0"));
        message.HasKey(m => m.MessageId);
        message.Property(m => m.MessageId).ValueGeneratedNever();
        message.Property(m => m.Exchange).HasMaxLength(100);
        message.Property(m => m.RoutingKey).HasMaxLength(150);
        message.Property(m => m.Type).HasMaxLength(100);
        message.Property(m => m.CorrelationId).HasMaxLength(100);
        message.Property(m => m.Payload).HasColumnType("jsonb");
        message.Property(m => m.LastError).HasMaxLength(OutboxMessage.ErrorMaxLength);
        // Les messages en attente, les plus anciens d'abord.
        message.HasIndex(m => m.CreatedAt).HasFilter("published_at IS NULL");
    }
}
