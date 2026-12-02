using CloudMart.Orders.Data;

namespace CloudMart.Orders.Messaging;

/// <summary>
/// Polls the embedded transactional outbox and publishes messages. Orders stay
/// accepted when RabbitMQ is down; the outbox retries with exponential backoff.
/// </summary>
public sealed class OutboxDispatcher(
    OrderRepository repository,
    OrderEventPublisher publisher,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pending = await repository.GetPendingOutboxAsync(20, stoppingToken);
                repository.RecordPendingMetric(checked((int)await repository.CountPendingOutboxAsync(stoppingToken)));

                foreach (var order in pending)
                {
                    if (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }

                    try
                    {
                        await publisher.PublishAsync(order, stoppingToken);
                        await repository.MarkOutboxPublishedAsync(order.Id, stoppingToken);
                        logger.LogInformation(
                            "Published outbox event {EventId} for order {OrderId} after {Attempts} attempt(s)",
                            order.Outbox.EventId,
                            order.Id,
                            order.Outbox.Attempts + 1);
                    }
                    catch (Exception ex)
                    {
                        await repository.MarkOutboxFailedAsync(
                            order.Id,
                            order.Outbox.Attempts + 1,
                            ex.Message,
                            stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Outbox dispatcher loop failed");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
