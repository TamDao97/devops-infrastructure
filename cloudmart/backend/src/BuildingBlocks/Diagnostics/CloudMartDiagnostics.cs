using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CloudMart.BuildingBlocks.Diagnostics;

/// <summary>
/// Single place for custom ActivitySource/Meter so every service emits
/// consistent telemetry names that dashboards and alerts can rely on.
/// </summary>
public static class CloudMartDiagnostics
{
    public const string ServiceNamespace = "cloudmart";

    public static readonly ActivitySource ActivitySource = new("CloudMart", "1.0.0");
    public static readonly Meter Meter = new("CloudMart", "1.0.0");

    public static readonly Counter<long> OrdersCreated =
        Meter.CreateCounter<long>("cloudmart.orders.created", "{order}", "Orders accepted by the order service");

    public static readonly Counter<long> OrdersFailed =
        Meter.CreateCounter<long>("cloudmart.orders.failed", "{order}", "Orders rejected or failed");

    public static readonly Histogram<double> OrderDuration =
        Meter.CreateHistogram<double>("cloudmart.orders.duration", "ms", "End-to-end order creation duration");

    public static readonly Histogram<double> CatalogSearchDuration =
        Meter.CreateHistogram<double>("cloudmart.catalog.search.duration", "ms", "Catalog search duration by query mode");

    public static readonly Counter<long> PaymentsAuthorized =
        Meter.CreateCounter<long>("cloudmart.payments.authorized", "{payment}", "Successful payment authorizations");

    public static readonly Counter<long> PaymentsFailed =
        Meter.CreateCounter<long>("cloudmart.payments.failed", "{payment}", "Failed payment authorizations");

    public static readonly Counter<long> NotificationsConsumed =
        Meter.CreateCounter<long>("cloudmart.notifications.consumed", "{message}", "Order notifications persisted");

    public static readonly Counter<long> RabbitPublished =
        Meter.CreateCounter<long>("cloudmart.rabbitmq.published", "{message}", "Messages published to RabbitMQ");

    public static readonly Counter<long> RabbitPublishFailed =
        Meter.CreateCounter<long>("cloudmart.rabbitmq.publish_failed", "{message}", "RabbitMQ publish attempts that failed");

    public static readonly Counter<long> ChaosInjections =
        Meter.CreateCounter<long>("cloudmart.chaos.injected", "{request}", "Chaos faults injected");

    public static readonly Gauge<int> OutboxPending =
        Meter.CreateGauge<int>("cloudmart.outbox.pending", "{message}", "Pending transactional outbox messages");

    public static readonly Gauge<int> RabbitConsumerConnected =
        Meter.CreateGauge<int>("cloudmart.rabbitmq.consumer_connected", "{connection}", "1 when the consumer is connected");
}
