using System.Diagnostics;
using System.Text.Json;
using CloudMart.BuildingBlocks.Diagnostics;
using CloudMart.BuildingBlocks.Security;
using CloudMart.Orders.Clients;
using CloudMart.Orders.Contracts;
using CloudMart.Orders.Data;
using CloudMart.Orders.Models;
using MongoDB.Bson;
using MongoDB.Driver;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace CloudMart.Orders.Services;

public sealed class OrderService(
    CurrentUser currentUser,
    OrderRepository repository,
    CatalogClient catalog,
    PaymentClient payments,
    ILogger<OrderService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly Stopwatch _stopwatch = new();

    public async Task<(OrderDto Order, bool Created)> CreateAsync(
        CreateOrderRequest request,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        _stopwatch.Restart();

        if (!currentUser.IsAuthenticated || string.IsNullOrWhiteSpace(currentUser.Id))
        {
            throw new OrderException(StatusCodes.Status401Unauthorized, "Unauthorized", "A valid bearer token is required.");
        }

        if (string.IsNullOrWhiteSpace(request.ProductId))
        {
            throw new OrderException(StatusCodes.Status400BadRequest, "Invalid product", "productId is required.");
        }

        if (request.Quantity is < 1 or > 20)
        {
            throw new OrderException(StatusCodes.Status400BadRequest, "Invalid quantity", "quantity must be between 1 and 20.");
        }

        var key = string.IsNullOrWhiteSpace(idempotencyKey)
            ? Guid.NewGuid().ToString("N")
            : idempotencyKey.Trim();

        if (key.Length > 100)
        {
            throw new OrderException(StatusCodes.Status400BadRequest, "Invalid idempotency key", "Idempotency-Key must be at most 100 characters.");
        }

        var existing = await repository.FindByUserIdempotencyAsync(currentUser.Id, key, cancellationToken);
        if (existing is not null)
        {
            CloudMartDiagnostics.OrdersCreated.Add(1,
                new KeyValuePair<string, object?>("order.replayed", true));
            return (OrderDto.From(existing), false);
        }

        using var activity = CloudMartDiagnostics.ActivitySource.StartActivity("order.create", ActivityKind.Internal);
        activity?.SetTag("order.user_id", currentUser.Id);
        activity?.SetTag("order.product_id", request.ProductId);
        activity?.SetTag("order.quantity", request.Quantity);
        activity?.SetTag("order.idempotency_key", key);

        var product = await catalog.GetProductAsync(request.ProductId, cancellationToken);
        if (product is null)
        {
            Fail("product_not_found");
            throw new OrderException(StatusCodes.Status404NotFound, "Product not found", "The requested product does not exist or is inactive.");
        }

        activity?.SetTag("order.product_name", product.Name);
        activity?.SetTag("order.unit_price", product.Price);

        var reservation = await catalog.ReserveAsync(product.Id, request.Quantity, cancellationToken);
        if (!reservation.Success)
        {
            Fail("stock_reservation_failed");
            throw new OrderException(StatusCodes.Status409Conflict, "Cannot reserve stock", reservation.Error ?? "Insufficient stock.");
        }

        activity?.AddEvent(new ActivityEvent("stock.reserved"));

        var orderId = ObjectId.GenerateNewId().ToString();
        var amount = product.Price * request.Quantity;
        var createdAt = DateTime.UtcNow;

        PaymentResult? payment = null;
        try
        {
            payment = await payments.AuthorizeAsync(
                orderId: orderId,
                userId: currentUser.Id,
                amount: amount,
                idempotencyKey: $"order:{currentUser.Id}:{key}",
                cancellationToken);

            activity?.AddEvent(new ActivityEvent("payment.authorized"));

            var eventId = Guid.NewGuid().ToString("N");
            var eventPayload = JsonSerializer.Serialize(new OrderCreatedEvent(
                eventId,
                orderId,
                currentUser.Id,
                currentUser.Email ?? string.Empty,
                product.Id,
                product.Name,
                request.Quantity,
                amount,
                createdAt), JsonOptions);

            var order = new Order
            {
                Id = orderId,
                UserId = currentUser.Id,
                UserEmail = currentUser.Email ?? string.Empty,
                IdempotencyKey = key,
                ProductId = product.Id,
                ProductName = product.Name,
                Quantity = request.Quantity,
                UnitPrice = product.Price,
                TotalAmount = amount,
                Status = "Confirmed",
                PaymentId = payment.Id,
                CreatedAt = createdAt,
                TraceId = activity?.TraceId.ToString(),
                Outbox = new OrderOutbox
                {
                    EventId = eventId,
                    EventType = "order.created",
                    Payload = eventPayload,
                    TraceParent = activity?.Id,
                    CreatedAt = createdAt,
                    NextAttemptAt = createdAt
                }
            };

            try
            {
                await repository.InsertAsync(order, cancellationToken);
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {
                // A concurrent retry won the race. The same idempotency key means the
                // winner owns the payment, so only release this request's stock.
                await TryReleaseStockAsync(product.Id, request.Quantity, cancellationToken);
                var winner = await repository.FindByUserIdempotencyAsync(currentUser.Id, key, cancellationToken);
                if (winner is not null)
                {
                    return (OrderDto.From(winner), false);
                }

                throw;
            }

            activity?.SetTag("order.id", order.Id);
            activity?.SetTag("order.payment_id", order.PaymentId);
            activity?.SetStatus(ActivityStatusCode.Ok);

            CloudMartDiagnostics.OrdersCreated.Add(1);
            CloudMartDiagnostics.OrderDuration.Record(
                _stopwatch.Elapsed.TotalMilliseconds,
                new KeyValuePair<string, object?>("order.status", "confirmed"));

            return (OrderDto.From(order), true);
        }
        catch (Exception ex) when (ex is not OrderException)
        {
            logger.LogError(ex, "Order creation failed after stock reservation");
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);

            if (payment is not null)
            {
                await TryCompensateAsync(product.Id, request.Quantity, payment.Id, cancellationToken);
            }
            else
            {
                await TryReleaseStockAsync(product.Id, request.Quantity, cancellationToken);
            }

            Fail("downstream_failure");

            // Keep the HTTP status aligned with the shared exception handler:
            // an open circuit is 503, a dependency timeout is 504, and any
            // other downstream failure is a 502.
            var (status, title, detail) = ex switch
            {
                BrokenCircuitException => (
                    StatusCodes.Status503ServiceUnavailable,
                    "Service Unavailable",
                    "A downstream circuit breaker is open. Stock/payment were compensated when possible."),
                TimeoutRejectedException => (
                    StatusCodes.Status504GatewayTimeout,
                    "Gateway Timeout",
                    "A downstream dependency timed out. Stock/payment were compensated when possible."),
                _ => (
                    StatusCodes.Status502BadGateway,
                    "Order could not be confirmed",
                    "A downstream service failed. Stock/payment were compensated when possible.")
            };

            throw new OrderException(status, title, detail);
        }
    }

    private static void Fail(string reason)
    {
        CloudMartDiagnostics.OrdersFailed.Add(1,
            new KeyValuePair<string, object?>("failure.reason", reason));
    }

    private async Task TryCompensateAsync(
        string productId,
        int quantity,
        string paymentId,
        CancellationToken cancellationToken)
    {
        try
        {
            await payments.VoidAsync(paymentId, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Could not void payment {PaymentId}; manual reconciliation is required", paymentId);
        }

        await TryReleaseStockAsync(productId, quantity, cancellationToken);
    }

    private async Task TryReleaseStockAsync(
        string productId,
        int quantity,
        CancellationToken cancellationToken)
    {
        try
        {
            await catalog.ReleaseAsync(productId, quantity, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogCritical(ex, "Could not release stock for {ProductId}; manual reconciliation is required", productId);
        }
    }
}
