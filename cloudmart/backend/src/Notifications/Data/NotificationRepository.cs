using CloudMart.Notifications.Contracts;
using CloudMart.Notifications.Models;
using MongoDB.Driver;

namespace CloudMart.Notifications.Data;

public sealed class NotificationRepository(IMongoDatabase database)
{
    private readonly IMongoCollection<Notification> _notifications =
        database.GetCollection<Notification>("notifications");

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        var indexes = new List<CreateIndexModel<Notification>>
        {
            new(
                Builders<Notification>.IndexKeys.Ascending(notification => notification.EventId),
                new CreateIndexOptions { Unique = true, Name = "ux_notifications_event_id" }),
            new(
                Builders<Notification>.IndexKeys
                    .Ascending(notification => notification.UserId)
                    .Descending(notification => notification.CreatedAt),
                new CreateIndexOptions { Name = "ix_notifications_user_created" })
        };

        await _notifications.Indexes.CreateManyAsync(indexes, cancellationToken);
    }

    /// <summary>
    /// Event ids are unique, making the consumer idempotent when RabbitMQ
    /// redelivers a message after an acknowledgement was lost.
    /// </summary>
    public async Task<bool> InsertIfNewAsync(
        Notification notification,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await _notifications.InsertOneAsync(notification, cancellationToken: cancellationToken);
            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            return false;
        }
    }

    public async Task<NotificationPage> ListByUserAsync(
        string userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var filter = Builders<Notification>.Filter.Eq(notification => notification.UserId, userId);

        var total = await _notifications.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        var unread = await _notifications.CountDocumentsAsync(
            filter & Builders<Notification>.Filter.Eq(notification => notification.ReadAt, null),
            cancellationToken: cancellationToken);

        var items = await _notifications.Find(filter)
            .SortByDescending(notification => notification.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync(cancellationToken);

        return new NotificationPage(items.Select(NotificationDto.From).ToList(), total, unread, page, pageSize);
    }

    public async Task<long> UnreadCountAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _notifications.CountDocumentsAsync(
            notification => notification.UserId == userId && notification.ReadAt == null,
            cancellationToken: cancellationToken);
    }

    public async Task<NotificationDto?> MarkReadAsync(
        string id,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var update = Builders<Notification>.Update.Set(notification => notification.ReadAt, DateTime.UtcNow);
        var options = new FindOneAndUpdateOptions<Notification> { ReturnDocument = ReturnDocument.After };

        var notification = await _notifications.FindOneAndUpdateAsync(
            item => item.Id == id && item.UserId == userId,
            update,
            options,
            cancellationToken);

        return notification is null ? null : NotificationDto.From(notification);
    }
}
