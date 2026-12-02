using CloudMart.Catalog.Contracts;
using CloudMart.Catalog.Data;
using CloudMart.Catalog.Models;

namespace CloudMart.Catalog.Endpoints;

public static class CatalogEndpoints
{
    public static WebApplication MapCatalogEndpoints(this WebApplication app)
    {
        var products = app.MapGroup("/api/products");

        products.MapGet("", async (
            string? search,
            string? category,
            decimal? minPrice,
            decimal? maxPrice,
            string? sort,
            int? page,
            int? pageSize,
            string? mode,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var query = new ProductQuery(
                    search,
                    category,
                    minPrice,
                    maxPrice,
                    sort,
                    page ?? 1,
                    pageSize ?? 20,
                    mode ?? "optimized");

                return Results.Ok(await repository.SearchAsync(query, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["mode"] = [ex.Message]
                });
            }
        });

        products.MapGet("/categories", async (
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
            Results.Ok(await repository.GetCategoryCountsAsync(cancellationToken)));

        var lab = products.MapGroup("/lab").RequireAuthorization("Admin");

        lab.MapGet("/explain", async (
            string? search,
            string? category,
            decimal? minPrice,
            decimal? maxPrice,
            string? sort,
            int? page,
            int? pageSize,
            string? mode,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var query = new ProductQuery(
                    search,
                    category,
                    minPrice,
                    maxPrice,
                    sort,
                    page ?? 1,
                    pageSize ?? 20,
                    mode ?? "optimized");

                return Results.Ok(await repository.ExplainSearchAsync(query, cancellationToken));
            }
            catch (ArgumentException ex)
            {
                return Results.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["mode"] = [ex.Message]
                });
            }
        });

        lab.MapPost("/seed", async (
            int? count,
            bool? reset,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            var result = await repository.SeedAsync(count ?? 20_000, reset ?? false, cancellationToken);
            return Results.Ok(result);
        });

        products.MapPost("", async (
            CreateProductRequest request,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(request.Sku))
            {
                errors["sku"] = ["SKU is required."];
            }

            if (string.IsNullOrWhiteSpace(request.Name))
            {
                errors["name"] = ["Name is required."];
            }

            if (request.Price <= 0)
            {
                errors["price"] = ["Price must be greater than zero."];
            }

            if (errors.Count > 0)
            {
                return Results.ValidationProblem(errors);
            }

            var sku = request.Sku.Trim().ToUpperInvariant();
            if (await repository.SkuExistsAsync(sku, cancellationToken))
            {
                return Results.Problem(title: "SKU already exists", statusCode: StatusCodes.Status409Conflict);
            }

            var product = new Product
            {
                Sku = sku,
                Name = request.Name.Trim(),
                Description = request.Description?.Trim() ?? string.Empty,
                Category = request.Category?.Trim() ?? "Accessories",
                Brand = request.Brand?.Trim() ?? "CloudMart",
                Price = request.Price,
                Stock = Math.Max(0, request.Stock),
                Rating = 0,
                Tags = request.Tags ?? [],
                CreatedAt = DateTime.UtcNow
            };

            await repository.InsertAsync(product, cancellationToken);
            return Results.Created($"/api/products/{product.Id}", ProductDto.From(product));
        }).RequireAuthorization("Admin");

        products.MapGet("/{id}", async (
            string id,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            var product = await repository.GetByIdAsync(id, cancellationToken);
            return product is null ? Results.NotFound() : Results.Ok(product);
        });

        var internalApi = app.MapGroup("/internal/products");

        internalApi.MapGet("/{id}", async (
            string id,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            var product = await repository.GetByIdAsync(id, cancellationToken);
            return product is null ? Results.NotFound() : Results.Ok(product);
        });

        internalApi.MapPost("/{id}/reserve", async (
            string id,
            ReserveStockRequest request,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            var result = await repository.ReserveAsync(id, request.Quantity, cancellationToken);
            return Results.Ok(result);
        });

        internalApi.MapPost("/{id}/release", async (
            string id,
            ReserveStockRequest request,
            CatalogRepository repository,
            CancellationToken cancellationToken) =>
        {
            var product = await repository.ReleaseAsync(id, request.Quantity, cancellationToken);
            return product is null
                ? Results.NotFound()
                : Results.Ok(new ReserveStockResponse(true, null, product));
        });

        return app;
    }
}
