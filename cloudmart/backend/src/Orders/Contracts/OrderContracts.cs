using CloudMart.Orders.Models;

namespace CloudMart.Orders.Contracts;

public sealed record CreateOrderRequest(string ProductId, int Quantity);

public sealed record OrderDto(
    string Id,
    string UserId,
    string UserEmail,
    string ProductId,
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    decimal TotalAmount,
    string Status,
    string PaymentId,
    DateTime CreatedAt,
    string? TraceId)
{
    public static OrderDto From(Order order) => new(
        order.Id,
        order.UserId,
        order.UserEmail,
        order.ProductId,
        order.ProductName,
        order.Quantity,
        order.UnitPrice,
        order.TotalAmount,
        order.Status,
        order.PaymentId,
        order.CreatedAt,
        order.TraceId);
}

public sealed record OrderPage(
    IReadOnlyList<OrderDto> Items,
    long Total,
    int Page,
    int PageSize);

public sealed record OrderStats(
    long TotalOrders,
    long OrdersToday,
    long PendingOutbox,
    decimal Revenue);

public sealed record OrderCreatedEvent(
    string EventId,
    string OrderId,
    string UserId,
    string UserEmail,
    string ProductId,
    string ProductName,
    int Quantity,
    decimal TotalAmount,
    DateTime CreatedAt);
