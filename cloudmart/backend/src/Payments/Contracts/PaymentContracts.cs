using CloudMart.Payments.Models;

namespace CloudMart.Payments.Contracts;

public sealed record AuthorizePaymentRequest(
    string OrderId,
    string UserId,
    decimal Amount,
    string IdempotencyKey);

public sealed record PaymentDto(
    string Id,
    string OrderId,
    string UserId,
    decimal Amount,
    string Status,
    string ProviderReference,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public static PaymentDto From(Payment payment) => new(
        payment.Id,
        payment.OrderId,
        payment.UserId,
        payment.Amount,
        payment.Status,
        payment.ProviderReference,
        payment.CreatedAt,
        payment.UpdatedAt);
}
