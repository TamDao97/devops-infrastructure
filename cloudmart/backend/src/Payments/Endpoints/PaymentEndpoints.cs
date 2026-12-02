using CloudMart.Payments.Contracts;
using CloudMart.Payments.Data;

namespace CloudMart.Payments.Endpoints;

public static class PaymentEndpoints
{
    public static WebApplication MapPaymentEndpoints(this WebApplication app)
    {
        var internalApi = app.MapGroup("/internal/payments");

        internalApi.MapPost("/authorize", async (
            AuthorizePaymentRequest request,
            PaymentRepository repository,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.OrderId) ||
                string.IsNullOrWhiteSpace(request.UserId) ||
                string.IsNullOrWhiteSpace(request.IdempotencyKey))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["payment"] = ["orderId, userId and idempotencyKey are required."]
                });
            }

            if (request.Amount <= 0)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["amount"] = ["Amount must be greater than zero."]
                });
            }

            var (payment, conflict) = await repository.AuthorizeAsync(request, cancellationToken);
            if (conflict)
            {
                return Results.Problem(
                    title: "Idempotency key conflict",
                    detail: "The idempotency key was already used with a different payload.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            return Results.Ok(payment);
        });

        internalApi.MapPost("/{id}/void", async (
            string id,
            PaymentRepository repository,
            CancellationToken cancellationToken) =>
        {
            var payment = await repository.VoidAsync(id, cancellationToken);
            return payment is null ? Results.NotFound() : Results.Ok(payment);
        });

        internalApi.MapGet("/{id}", async (
            string id,
            PaymentRepository repository,
            CancellationToken cancellationToken) =>
        {
            var payment = await repository.GetAsync(id, cancellationToken);
            return payment is null ? Results.NotFound() : Results.Ok(payment);
        });

        return app;
    }
}
