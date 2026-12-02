using CloudMart.BuildingBlocks.Diagnostics;
using CloudMart.Orders.Contracts;
using CloudMart.Orders.Models;
using MongoDB.Driver;

namespace CloudMart.Orders.Data;

public sealed class OrderRepository(IMongoDatabase database)
{
    private readonly IMongoCollection<Order> _orders = database.GetCollection<Order>("orders");

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        var indexes = new List<CreateIndexModel<Order>>
        {
            new(
                Builders<Order>.IndexKeys
                    .Ascending(order => order.UserId)
                    .Ascending(order => order.IdempotencyKey),
                new CreateIndexOptions { Unique = true, Name = "ux_orders_user_idempotency" }),
            new(
                Builders<Order>.IndexKeys
                    .Ascending(order => order.UserId)
                    .Descending(order => order.CreatedAt),
                new CreateIndexOptions { Name = "ix_orders_user_created" }),
            new(
                Builders<Order>.IndexKeys.Descending(order => order.CreatedAt),
                new CreateIndexOptions { Name = "ix_orders_created" }),
            new(
                Builders<Order>.IndexKeys
                    .Ascending("outbox.publishedAt")
                    .Ascending("outbox.nextAttemptAt"),
                new CreateIndexOptions { Name = "ix_orders_outbox_pending" })
        };

        await _orders.Indexes.CreateManyAsync(indexes, cancellationToken);
    }

    public Task<Order?> FindByUserIdempotencyAsync(
        string userId,
        string idempotencyKey,
        CancellationToken cancellationToken = default) =>
        _orders.Find(order => order.UserId == userId && order.IdempotencyKey == idempotencyKey)
            .FirstOrDefaultAsync(cancellationToken)!;

    public Task<Order?> GetByIdAsync(string id, CancellationToken cancellationToken = default) =>
        _orders.Find(order => order.Id == id).FirstOrDefaultAsync(cancellationToken)!;

    public Task InsertAsync(Order order, CancellationToken cancellationToken = default) =>
        _orders.InsertOneAsync(order, cancellationToken: cancellationToken);

    public async Task<OrderPage> ListByUserAsync(
        string userId,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);
        var filter = Builders<Order>.Filter.Eq(order => order.UserId, userId);

        var total = await _orders.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        var items = await _orders.Find(filter)
            .SortByDescending(order => order.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync(cancellationToken);

        return new OrderPage(items.Select(OrderDto.From).ToList(), total, page, pageSize);
    }

    public async Task<OrderPage> ListAllAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var total = await _orders.CountDocumentsAsync(
            FilterDefinition<Order>.Empty,
            cancellationToken: cancellationToken);

        var items = await _orders.Find(FilterDefinition<Order>.Empty)
            .SortByDescending(order => order.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync(cancellationToken);

        return new OrderPage(items.Select(OrderDto.From).ToList(), total, page, pageSize);
    }

    public async Task<OrderStats> GetStatsAsync(CancellationToken cancellationToken = default)
    {
        var today = DateTime.UtcNow.Date;
        var total = await _orders.CountDocumentsAsync(
            FilterDefinition<Order>.Empty,
            cancellationToken: cancellationToken);
        var todayCount = await _orders.CountDocumentsAsync(
            order => order.CreatedAt >= today,
            cancellationToken: cancellationToken);
        var pending = await CountPendingOutboxAsync(cancellationToken);

        var revenuePipeline = _orders.Aggregate()
            .Match(order => order.Status == "Confirmed")
            .Group(_ => 1, group => new { Total = group.Sum(order => order.TotalAmount) });

        var revenue = await revenuePipeline.FirstOrDefaultAsync(cancellationToken);
        return new OrderStats(total, todayCount, pending, revenue?.Total ?? 0);
    }

    public async Task<IReadOnlyList<Order>> GetPendingOutboxAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;
        var filter = Builders<Order>.Filter.And(
            Builders<Order>.Filter.Eq(order => order.Outbox.PublishedAt, null),
            Builders<Order>.Filter.Lte(order => order.Outbox.NextAttemptAt, now));

        return await _orders.Find(filter)
            .SortBy(order => order.Outbox.CreatedAt)
            .Limit(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);
    }

    public async Task<long> CountPendingOutboxAsync(CancellationToken cancellationToken = default)
    {
        return await _orders.CountDocumentsAsync(
            Builders<Order>.Filter.Eq(order => order.Outbox.PublishedAt, null),
            cancellationToken: cancellationToken);
    }

    public Task MarkOutboxPublishedAsync(string orderId, CancellationToken cancellationToken = default)
    {
        var update = Builders<Order>.Update
            .Set(order => order.Outbox.PublishedAt, DateTime.UtcNow)
            .Set(order => order.Outbox.LastError, null)
            .Inc(order => order.Outbox.Attempts, 1);

        return _orders.UpdateOneAsync(order => order.Id == orderId, update, cancellationToken: cancellationToken);
    }

    public Task MarkOutboxFailedAsync(
        string orderId,
        int attempts,
        string error,
        CancellationToken cancellationToken = default)
    {
        var nextAttempt = DateTime.UtcNow.AddSeconds(Math.Min(60, Math.Pow(2, Math.Clamp(attempts, 1, 6))));
        var update = Builders<Order>.Update
            .Set(order => order.Outbox.LastError, error.Length > 1_000 ? error[..1_000] : error)
            .Set(order => order.Outbox.NextAttemptAt, nextAttempt)
            .Inc(order => order.Outbox.Attempts, 1);

        return _orders.UpdateOneAsync(order => order.Id == orderId, update, cancellationToken: cancellationToken);
    }

    public Task<long> CountByUserAsync(string userId, CancellationToken cancellationToken = default) =>
        _orders.CountDocumentsAsync(order => order.UserId == userId, cancellationToken: cancellationToken);

    public void RecordPendingMetric(int pending) => CloudMartDiagnostics.OutboxPending.Record(pending);
}
