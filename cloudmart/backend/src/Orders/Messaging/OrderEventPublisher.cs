using System.Diagnostics;
using System.Text;
using CloudMart.BuildingBlocks.Diagnostics;
using CloudMart.BuildingBlocks.Messaging;
using CloudMart.Orders.Models;
using RabbitMQ.Client;

namespace CloudMart.Orders.Messaging;

public sealed class OrderEventPublisher(
    RabbitMqConnection connection,
    ILogger<OrderEventPublisher> logger)
{
    public async Task PublishAsync(Order order, CancellationToken cancellationToken = default)
    {
        var links = Array.Empty<ActivityLink>();
        if (ActivityContext.TryParse(order.Outbox.TraceParent, null, isRemote: true, out var originalContext))
        {
            links = [new ActivityLink(originalContext)];
        }

        using var activity = CloudMartDiagnostics.ActivitySource.StartActivity(
            "order.created publish",
            ActivityKind.Producer,
            parentContext: default,
            tags:
            [
                new KeyValuePair<string, object?>("messaging.system", "rabbitmq"),
                new KeyValuePair<string, object?>("messaging.destination.name", RabbitMqTopology.EventsExchange),
                new KeyValuePair<string, object?>("messaging.operation", "publish"),
                new KeyValuePair<string, object?>("messaging.message.id", order.Outbox.EventId),
                new KeyValuePair<string, object?>("order.id", order.Id)
            ],
            links: links);

        var channel = await connection.CreateChannelAsync(cancellationToken);
        try
        {
            await RabbitMqTopology.DeclareAsync(channel, cancellationToken);

            var headers = new Dictionary<string, object?>();
            RabbitMqTrace.Inject(activity, headers);

            var properties = new BasicProperties
            {
                Persistent = true,
                ContentType = "application/json",
                ContentEncoding = "utf-8",
                MessageId = order.Outbox.EventId,
                Type = order.Outbox.EventType,
                AppId = "cloudmart-orders",
                Headers = headers
            };

            var body = Encoding.UTF8.GetBytes(order.Outbox.Payload);
            await channel.BasicPublishAsync(
                exchange: RabbitMqTopology.EventsExchange,
                routingKey: RabbitMqTopology.OrderCreatedRoutingKey,
                mandatory: true,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);

            activity?.SetStatus(ActivityStatusCode.Ok);
            CloudMartDiagnostics.RabbitPublished.Add(1);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            CloudMartDiagnostics.RabbitPublishFailed.Add(1);
            logger.LogWarning(ex, "Publishing outbox event {EventId} failed", order.Outbox.EventId);
            throw;
        }
        finally
        {
            try
            {
                await channel.CloseAsync(cancellationToken);
            }
            catch
            {
                // The connection might already be gone; outbox retry handles it.
            }

            await channel.DisposeAsync();
        }
    }
}
