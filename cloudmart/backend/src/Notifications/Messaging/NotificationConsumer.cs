using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CloudMart.BuildingBlocks.Diagnostics;
using CloudMart.BuildingBlocks.Messaging;
using CloudMart.Notifications.Contracts;
using CloudMart.Notifications.Data;
using CloudMart.Notifications.Models;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace CloudMart.Notifications.Messaging;

public sealed class NotificationConsumer(
    RabbitMqConnection connection,
    NotificationRepository repository,
    ILogger<NotificationConsumer> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                CloudMartDiagnostics.RabbitConsumerConnected.Record(0);
                logger.LogError(ex, "Notification consumer disconnected; retrying in 5s");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }

        CloudMartDiagnostics.RabbitConsumerConnected.Record(0);
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var channel = await connection.CreateChannelAsync(stoppingToken);
        await RabbitMqTopology.DeclareAsync(channel, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, eventArgs) =>
        {
            await HandleAsync(channel, eventArgs, stoppingToken);
        };

        await channel.BasicConsumeAsync(
            queue: RabbitMqTopology.NotificationsQueue,
            autoAck: false,
            consumerTag: "cloudmart-notifications",
            noLocal: false,
            exclusive: false,
            arguments: null,
            consumer: consumer,
            cancellationToken: stoppingToken);

        CloudMartDiagnostics.RabbitConsumerConnected.Record(1);
        logger.LogInformation("Notification consumer connected and waiting for order.created events");

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            CloudMartDiagnostics.RabbitConsumerConnected.Record(0);
            try
            {
                await channel.CloseAsync(CancellationToken.None);
            }
            catch
            {
                // Ignore close errors during shutdown.
            }

            await channel.DisposeAsync();
        }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs eventArgs, CancellationToken stoppingToken)
    {
        var traceParent = RabbitMqTrace.Extract(eventArgs.BasicProperties.Headers);
        using var activity = CloudMartDiagnostics.ActivitySource.StartActivity(
            "order.created process",
            ActivityKind.Consumer,
            parentContext: traceParent ?? default,
            tags:
            [
                new KeyValuePair<string, object?>("messaging.system", "rabbitmq"),
                new KeyValuePair<string, object?>("messaging.destination.name", RabbitMqTopology.NotificationsQueue),
                new KeyValuePair<string, object?>("messaging.operation", "process"),
                new KeyValuePair<string, object?>("messaging.message.id", eventArgs.BasicProperties.MessageId)
            ]);

        try
        {
            var body = Encoding.UTF8.GetString(eventArgs.Body.Span);
            var message = JsonSerializer.Deserialize<OrderCreatedEvent>(body, JsonOptions)
                ?? throw new InvalidOperationException("OrderCreated event could not be deserialized.");

            var notification = new Notification
            {
                EventId = message.EventId,
                OrderId = message.OrderId,
                UserId = message.UserId,
                UserEmail = message.UserEmail,
                Title = "Order confirmed",
                Message =
                    $"Your order for {message.Quantity} x {message.ProductName} was confirmed. " +
                    $"Total: {message.TotalAmount:0.00} USD.",
                CreatedAt = DateTime.UtcNow
            };

            var inserted = false;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    inserted = await repository.InsertIfNewAsync(notification, stoppingToken);
                    break;
                }
                catch (Exception ex) when (attempt < 3)
                {
                    logger.LogWarning(ex, "Notification persistence attempt {Attempt} failed", attempt);
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), stoppingToken);
                }
            }

            await channel.BasicAckAsync(eventArgs.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
            CloudMartDiagnostics.NotificationsConsumed.Add(1,
                new KeyValuePair<string, object?>("notification.duplicate", !inserted));

            if (inserted)
            {
                logger.LogInformation(
                    "Notification created for order {OrderId} and user {UserId}",
                    message.OrderId,
                    message.UserId);
            }
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            logger.LogError(ex, "Notification message failed; routing to dead-letter queue");
            await channel.BasicNackAsync(eventArgs.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
        }
    }
}
