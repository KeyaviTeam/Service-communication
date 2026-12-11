using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Atoo.Communication.Api.Events;

/// <summary>
/// Tâche de fond qui vide l'outbox : toutes les 2 secondes (tout de suite
/// si un lot était plein), elle confie un lot à <see cref="OutboxDispatcher"/>.
/// </summary>
/// <remarks>
/// <b>Panne de RabbitMQ ou de la base.</b> Les messages et les appels continuent d'être
/// enregistrés : les notifications attendent dans l'outbox. La tâche refait sa
/// connexion toutes les 5 secondes et reprend où elle en était.
/// </remarks>
public sealed partial class OutboxPublisher(
    IOptions<RabbitMqOptions> options,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<OutboxPublisher> logger) : BackgroundService
{
    internal static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PurgeInterval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            // RabbitMqConsumer le signale déjà dans le journal.
            return;
        }

        var factory = settings.CreateFactory("communication-service-outbox");
        var lastPurge = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await factory.CreateConnectionAsync(stoppingToken);
                // Confirmations activées et suivies : BasicPublishAsync ne rend
                // la main qu'une fois le message accepté (ou refusé) par RabbitMQ.
                await using var channel = await connection.CreateChannelAsync(
                    new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
                    stoppingToken);
                LogConnected(logger);

                while (!stoppingToken.IsCancellationRequested)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var dispatcher = scope.ServiceProvider.GetRequiredService<OutboxDispatcher>();
                    var taken = await dispatcher.PublishBatchAsync(channel, stoppingToken);

                    if (clock.GetUtcNow() - lastPurge > PurgeInterval)
                    {
                        await dispatcher.PurgeAsync(stoppingToken);
                        lastPurge = clock.GetUtcNow();
                    }
                    if (taken < OutboxDispatcher.BatchSize)
                    {
                        await Task.Delay(PollInterval, clock, stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                // Le message de l'exception ne contient pas le mot de passe.
                LogFailed(logger, error.GetType().Name, error.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Outbox : connecté à RabbitMQ, envoi des messages en attente.")]
    private static partial void LogConnected(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox : envoi interrompu ({Error} : {Detail}) ; nouvel essai dans 5 s.")]
    private static partial void LogFailed(ILogger logger, string error, string detail);
}
