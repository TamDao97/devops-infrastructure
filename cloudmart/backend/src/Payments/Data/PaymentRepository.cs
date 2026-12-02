using CloudMart.BuildingBlocks.Diagnostics;
using CloudMart.Payments.Contracts;
using CloudMart.Payments.Models;
using MongoDB.Driver;

namespace CloudMart.Payments.Data;

public sealed class PaymentRepository(IMongoDatabase database, ILogger<PaymentRepository> logger)
{
    private readonly IMongoCollection<Payment> _payments = database.GetCollection<Payment>("payments");

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        await _payments.Indexes.CreateOneAsync(
            new CreateIndexModel<Payment>(
                Builders<Payment>.IndexKeys.Ascending(payment => payment.IdempotencyKey),
                new CreateIndexOptions { Unique = true, Name = "ux_payments_idempotency_key" }),
            cancellationToken: cancellationToken);

        await _payments.Indexes.CreateOneAsync(
            new CreateIndexModel<Payment>(
                Builders<Payment>.IndexKeys.Ascending(payment => payment.OrderId),
                new CreateIndexOptions { Name = "ix_payments_order_id" }),
            cancellationToken: cancellationToken);
    }

    public async Task<(PaymentDto? Payment, bool Conflict)> AuthorizeAsync(
        AuthorizePaymentRequest request,
        CancellationToken cancellationToken = default)
    {
        var existing = await _payments.Find(payment => payment.IdempotencyKey == request.IdempotencyKey)
            .FirstOrDefaultAsync(cancellationToken);

        if (existing is not null)
        {
            var sameRequest =
                existing.OrderId == request.OrderId &&
                existing.UserId == request.UserId &&
                existing.Amount == request.Amount;

            return (sameRequest ? PaymentDto.From(existing) : null, !sameRequest);
        }

        var payment = new Payment
        {
            OrderId = request.OrderId,
            UserId = request.UserId,
            Amount = request.Amount,
            IdempotencyKey = request.IdempotencyKey,
            Status = "Authorized",
            ProviderReference = $"PAY-{Guid.NewGuid():N}"[..20]
        };

        try
        {
            await _payments.InsertOneAsync(payment, cancellationToken: cancellationToken);
            CloudMartDiagnostics.PaymentsAuthorized.Add(1);
            return (PaymentDto.From(payment), false);
        }
        catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
        {
            existing = await _payments.Find(item => item.IdempotencyKey == request.IdempotencyKey)
                .FirstOrDefaultAsync(cancellationToken);

            if (existing is not null && existing.OrderId == request.OrderId && existing.Amount == request.Amount)
            {
                return (PaymentDto.From(existing), false);
            }

            logger.LogWarning("Idempotency key {Key} was reused with a different payload", request.IdempotencyKey);
            return (null, true);
        }
    }

    public async Task<PaymentDto?> VoidAsync(string id, CancellationToken cancellationToken = default)
    {
        var update = Builders<Payment>.Update
            .Set(payment => payment.Status, "Voided")
            .Set(payment => payment.UpdatedAt, DateTime.UtcNow);

        var options = new FindOneAndUpdateOptions<Payment> { ReturnDocument = ReturnDocument.After };
        var payment = await _payments.FindOneAndUpdateAsync(
            item => item.Id == id && item.Status == "Authorized",
            update,
            options,
            cancellationToken);

        if (payment is null)
        {
            payment = await _payments.Find(item => item.Id == id).FirstOrDefaultAsync(cancellationToken);
        }

        return payment is null ? null : PaymentDto.From(payment);
    }

    public async Task<PaymentDto?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var payment = await _payments.Find(item => item.Id == id).FirstOrDefaultAsync(cancellationToken);
        return payment is null ? null : PaymentDto.From(payment);
    }
}
