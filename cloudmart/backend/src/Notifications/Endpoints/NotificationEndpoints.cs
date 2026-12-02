using CloudMart.BuildingBlocks.Security;
using CloudMart.Notifications.Data;

namespace CloudMart.Notifications.Endpoints;

public static class NotificationEndpoints
{
    public static WebApplication MapNotificationEndpoints(this WebApplication app)
    {
        var notifications = app.MapGroup("/api/notifications").RequireAuthorization();

        notifications.MapGet("", async (
            int? page,
            int? pageSize,
            CurrentUser currentUser,
            NotificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var result = await repository.ListByUserAsync(
                currentUser.RequireId(),
                page ?? 1,
                pageSize ?? 20,
                cancellationToken);

            return Results.Ok(result);
        });

        notifications.MapGet("/unread-count", async (
            CurrentUser currentUser,
            NotificationRepository repository,
            CancellationToken cancellationToken) =>
            Results.Ok(new { unread = await repository.UnreadCountAsync(currentUser.RequireId(), cancellationToken) }));

        notifications.MapPost("/{id}/read", async (
            string id,
            CurrentUser currentUser,
            NotificationRepository repository,
            CancellationToken cancellationToken) =>
        {
            var notification = await repository.MarkReadAsync(id, currentUser.RequireId(), cancellationToken);
            return notification is null ? Results.NotFound() : Results.Ok(notification);
        });

        return app;
    }
}
