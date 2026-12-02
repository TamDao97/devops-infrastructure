using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CloudMart.BuildingBlocks.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMq";

    public string ConnectionString { get; set; } = "amqp://cloudmart:cloudmart@localhost:5672/";
    public string ClientName { get; set; } = "cloudmart-service";
}

public static class RabbitMqServiceCollectionExtensions
{
    public static IServiceCollection AddCloudMartRabbitMq(
        this IServiceCollection services,
        IConfiguration configuration,
        string clientName)
    {
        var connectionString =
            configuration["RabbitMq:ConnectionString"]
            ?? configuration["RABBITMQ_URI"]
            ?? "amqp://cloudmart:cloudmart@localhost:5672/";

        services.Configure<RabbitMqOptions>(configuration.GetSection(RabbitMqOptions.SectionName));
        services.AddSingleton(new RabbitMqOptions
        {
            ConnectionString = connectionString,
            ClientName = clientName
        });
        services.AddSingleton<RabbitMqConnection>();

        return services;
    }
}

public static class RabbitMqTopology
{
    public const string EventsExchange = "cloudmart.events";
    public const string DeadLetterExchange = "cloudmart.dlx";
    public const string NotificationsQueue = "cloudmart.notifications";
    public const string NotificationsDeadLetterQueue = "cloudmart.notifications.dlq";
    public const string OrderCreatedRoutingKey = "order.created";
    public const string OrderCreatedFailedRoutingKey = "order.created.failed";

    public static async Task DeclareAsync(IChannel channel, CancellationToken cancellationToken = default)
    {
        await channel.ExchangeDeclareAsync(
            exchange: EventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: DeadLetterExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        var queueArguments = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = DeadLetterExchange,
            ["x-dead-letter-routing-key"] = OrderCreatedFailedRoutingKey
        };

        await channel.QueueDeclareAsync(
            queue: NotificationsQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArguments,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: NotificationsQueue,
            exchange: EventsExchange,
            routingKey: OrderCreatedRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: NotificationsDeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: NotificationsDeadLetterQueue,
            exchange: DeadLetterExchange,
            routingKey: OrderCreatedFailedRoutingKey,
            arguments: null,
            cancellationToken: cancellationToken);
    }
}
