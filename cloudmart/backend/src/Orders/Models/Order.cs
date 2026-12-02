using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace CloudMart.Orders.Models;

public sealed class Order
{
    [BsonId]
    [BsonRepresentation(BsonType.ObjectId)]
    public string Id { get; set; } = ObjectId.GenerateNewId().ToString();

    [BsonElement("userId")]
    public string UserId { get; set; } = string.Empty;

    [BsonElement("userEmail")]
    public string UserEmail { get; set; } = string.Empty;

    [BsonElement("idempotencyKey")]
    public string IdempotencyKey { get; set; } = string.Empty;

    [BsonElement("productId")]
    public string ProductId { get; set; } = string.Empty;

    [BsonElement("productName")]
    public string ProductName { get; set; } = string.Empty;

    [BsonElement("quantity")]
    public int Quantity { get; set; }

    [BsonElement("unitPrice")]
    public decimal UnitPrice { get; set; }

    [BsonElement("totalAmount")]
    public decimal TotalAmount { get; set; }

    [BsonElement("status")]
    public string Status { get; set; } = "Confirmed";

    [BsonElement("paymentId")]
    public string PaymentId { get; set; } = string.Empty;

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [BsonElement("traceId")]
    public string? TraceId { get; set; }

    [BsonElement("outbox")]
    public OrderOutbox Outbox { get; set; } = new();
}

public sealed class OrderOutbox
{
    [BsonElement("eventId")]
    public string EventId { get; set; } = Guid.NewGuid().ToString("N");

    [BsonElement("eventType")]
    public string EventType { get; set; } = "order.created";

    [BsonElement("payload")]
    public string Payload { get; set; } = string.Empty;

    [BsonElement("traceParent")]
    public string? TraceParent { get; set; }

    [BsonElement("createdAt")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [BsonElement("publishedAt")]
    public DateTime? PublishedAt { get; set; }

    [BsonElement("attempts")]
    public int Attempts { get; set; }

    [BsonElement("lastError")]
    public string? LastError { get; set; }

    [BsonElement("nextAttemptAt")]
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
}
