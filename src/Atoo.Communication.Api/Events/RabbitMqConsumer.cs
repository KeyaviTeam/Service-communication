using Atoo.Communication.Api.Operations;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Atoo.Communication.Api.Events;

/// <summary>
/// Lit les files du service Communication et confie chaque message à
/// <see cref="MessageProcessor"/>. Tourne en tâche de fond, à côté de l'API.
/// </summary>
/// <remarks>
/// <para>
/// Règles communes (guide RabbitMQ d'atoo-infra) : accusé de réception
/// MANUEL, envoyé seulement après l'enregistrement en base ; préchargement
/// limité ; aucune file ni exchange déclaré ici.
/// </para>
/// <para>
/// <b>Panne de RabbitMQ.</b> L'API continue de répondre. Le client se
/// reconnecte tout seul ; si la toute première connexion échoue, on
/// réessaie toutes les 5 secondes.
/// </para>
/// </remarks>
public sealed partial class RabbitMqConsumer(
    IOptions<RabbitMqOptions> options,
    IServiceScopeFactory scopes,
    CommunicationMetrics metrics,
    ILogger<RabbitMqConsumer> logger) : BackgroundService
{
    private static readonly Func<ILogger, string, IDisposable?> TraceScope =
        LoggerMessage.DefineScope<string>("X-Trace-Id {AtooTraceId}");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        var factory = settings.CreateFactory("communication-service");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await factory.CreateConnectionAsync(stoppingToken);
                var channels = new List<IChannel>();
                foreach (var queue in settings.Queues)
                {
                    channels.Add(await ConsumeAsync(connection, queue, settings.Prefetch, stoppingToken));
                }
                LogConnected(logger, settings.Queues);

                // La reconnexion après une coupure est faite par le client lui-même.
                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                // Le message de l'exception ne contient pas le mot de passe.
                LogConnectionFailed(logger, error.GetType().Name, error.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    private async Task<IChannel> ConsumeAsync(IConnection connection, string queue, ushort prefetch, CancellationToken stoppingToken)
    {
        var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: prefetch, global: false, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => HandleAsync(channel, queue, delivery, stoppingToken);
        await channel.BasicConsumeAsync(queue, autoAck: false, consumer, stoppingToken);
        return channel;
    }

    /// <summary>Un message : traité puis confirmé, ou rendu (file d'erreur, ou nouvel essai).</summary>
    private async Task HandleAsync(IChannel channel, string queue, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        MessageEnvelope envelope;
        try
        {
            envelope = MessageEnvelope.Parse(delivery.Body);
        }
        catch (InvalidMessageException invalid)
        {
            LogRejected(logger, queue, "?", invalid.Message);
            metrics.MessageHandled("unknown", "rejected");
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, CancellationToken.None);
            return;
        }

        // Toutes les lignes de journal de ce message portent son identifiant de trace.
        using var trace = TraceScope(logger, envelope.CorrelationId);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var outcome = await scope.ServiceProvider.GetRequiredService<MessageProcessor>().ProcessAsync(envelope, stoppingToken);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, CancellationToken.None);
            LogHandled(logger, envelope.Type, envelope.MessageId, outcome);
            metrics.MessageHandled(envelope.Type, outcome.ToString().ToLowerInvariant());
        }
        catch (InvalidMessageException invalid)
        {
            // Inutilisable : tout de suite en file d'erreur, sans boucler.
            LogRejected(logger, queue, envelope.Type, invalid.Message);
            metrics.MessageHandled(envelope.Type, "rejected");
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: false, CancellationToken.None);
        }
        catch (Exception error)
        {
            // Passager (base indisponible, écriture concurrente) : rendu à
            // RabbitMQ, qui le redonnera, et le mettra en file d'erreur après
            // 5 échecs. Une courte pause avant
            // de le rendre évite d'user ces 5 essais en une seconde pendant
            // une coupure de la base.
            LogRetried(logger, envelope.Type, envelope.MessageId, error.GetType().Name, error.Message);
            metrics.MessageHandled(envelope.Type, "retried");
            if (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(RetryPause(delivery), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
        }
    }

    /// <summary>1 s, 2 s, 4 s, 8 s… selon le nombre de livraisons déjà ratées (en-tête des files quorum).</summary>
    internal static TimeSpan RetryPause(BasicDeliverEventArgs delivery)
    {
        long failures = 0;
        if (delivery.BasicProperties.Headers?.TryGetValue("x-delivery-count", out var count) == true)
        {
            failures = count switch
            {
                long l => l,
                int i => i,
                _ => 0,
            };
        }
        return TimeSpan.FromSeconds(Math.Pow(2, Math.Clamp(failures, 0, 4)));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ désactivé (RabbitMq:Enabled = false) : aucune file n'est lue.")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "RabbitMQ connecté ; files lues : {Queues}.")]
    private static partial void LogConnected(ILogger logger, string[] queues);

    [LoggerMessage(Level = LogLevel.Error, Message = "Connexion à RabbitMQ impossible ({Error} : {Detail}) ; nouvel essai dans 5 s.")]
    private static partial void LogConnectionFailed(ILogger logger, string error, string detail);

    [LoggerMessage(Level = LogLevel.Information, Message = "Message {Type} {MessageId} : {Outcome}.")]
    private static partial void LogHandled(ILogger logger, string type, Guid messageId, MessageOutcome outcome);

    [LoggerMessage(Level = LogLevel.Error, Message = "Message rejeté vers la file d'erreur ({Queue}, {Type}) : {Reason}")]
    private static partial void LogRejected(ILogger logger, string queue, string type, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {Type} {MessageId} remis en file ({Error} : {Detail}).")]
    private static partial void LogRetried(ILogger logger, string type, Guid messageId, string error, string detail);
}
