using System.Net.Http.Json;

namespace CloudMart.Orders.Clients;

public sealed class PaymentClient(HttpClient httpClient)
{
    public async Task<PaymentResult> AuthorizeAsync(
        string orderId,
        string userId,
        decimal amount,
        string idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "/internal/payments/authorize",
            new { orderId, userId, amount, idempotencyKey },
            cancellationToken);

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<PaymentResult>(cancellationToken)
            ?? throw new InvalidOperationException("Empty payment response.");
    }

    public async Task VoidAsync(string paymentId, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsync(
            $"/internal/payments/{paymentId}/void",
            content: null,
            cancellationToken);

        response.EnsureSuccessStatusCode();
    }
}

public sealed record PaymentResult(
    string Id,
    string OrderId,
    string UserId,
    decimal Amount,
    string Status,
    string ProviderReference,
    DateTime CreatedAt,
    DateTime UpdatedAt);
