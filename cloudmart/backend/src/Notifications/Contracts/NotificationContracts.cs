using CloudMart.Notifications.Models;

namespace CloudMart.Notifications.Contracts;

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

public sealed record NotificationDto(
    string Id,
    string OrderId,
    string Title,
    string Message,
    DateTime CreatedAt,
    DateTime? ReadAt)
{
    public static NotificationDto From(Notification notification) => new(
        notification.Id,
        notification.OrderId,
        notification.Title,
        notification.Message,
        notification.CreatedAt,
        notification.ReadAt);
}

public sealed record NotificationPage(
    IReadOnlyList<NotificationDto> Items,
    long Total,
    long Unread,
    int Page,
    int PageSize);
