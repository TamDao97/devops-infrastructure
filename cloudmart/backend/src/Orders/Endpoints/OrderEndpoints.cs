using CloudMart.BuildingBlocks.Security;
using CloudMart.Orders.Contracts;
using CloudMart.Orders.Data;
using CloudMart.Orders.Services;

namespace CloudMart.Orders.Endpoints;

public static class OrderEndpoints
{
    public static WebApplication MapOrderEndpoints(this WebApplication app)
    {
        var orders = app.MapGroup("/api/orders").RequireAuthorization();

        orders.MapPost("", async (
            HttpRequest httpRequest,
            CreateOrderRequest request,
            OrderService service,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var idempotencyKey = httpRequest.Headers["Idempotency-Key"].FirstOrDefault();
                var (order, created) = await service.CreateAsync(request, idempotencyKey, cancellationToken);

                return created
                    ? Results.Created($"/api/orders/{order.Id}", order)
                    : Results.Ok(order);
            }
            catch (OrderException ex)
            {
                return Results.Problem(
                    title: ex.Title,
                    detail: ex.Message,
                    statusCode: ex.StatusCode);
            }
        });

        orders.MapGet("", async (
            int? page,
            int? pageSize,
            CurrentUser currentUser,
            OrderRepository repository,
            CancellationToken cancellationToken) =>
        {
            var result = await repository.ListByUserAsync(
                currentUser.RequireId(),
                page ?? 1,
                pageSize ?? 20,
                cancellationToken);

            return Results.Ok(result);
        });

        orders.MapGet("/{id}", async (
            string id,
            CurrentUser currentUser,
            OrderRepository repository,
            CancellationToken cancellationToken) =>
        {
            var order = await repository.GetByIdAsync(id, cancellationToken);
            if (order is null)
            {
                return Results.NotFound();
            }

            if (!currentUser.IsAdmin && order.UserId != currentUser.Id)
            {
                return Results.NotFound();
            }

            return Results.Ok(OrderDto.From(order));
        });

        orders.MapGet("/admin/all", async (
            int? page,
            int? pageSize,
            OrderRepository repository,
            CancellationToken cancellationToken) =>
        {
            var result = await repository.ListAllAsync(
                page ?? 1,
                pageSize ?? 50,
                cancellationToken);

            return Results.Ok(result);
        }).RequireAuthorization("Admin");

        orders.MapGet("/admin/stats", async (
            OrderRepository repository,
            CancellationToken cancellationToken) =>
            Results.Ok(await repository.GetStatsAsync(cancellationToken)))
            .RequireAuthorization("Admin");

        return app;
    }
}
