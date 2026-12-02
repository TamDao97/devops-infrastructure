using CloudMart.Catalog.Models;

namespace CloudMart.Catalog.Contracts;

public sealed record ProductQuery(
    string? Search = null,
    string? Category = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    string? Sort = null,
    int Page = 1,
    int PageSize = 20,
    string Mode = "optimized");

public sealed record ProductDto(
    string Id,
    string Sku,
    string Name,
    string Description,
    string Category,
    string Brand,
    decimal Price,
    int Stock,
    double Rating,
    IReadOnlyList<string> Tags,
    bool IsActive,
    DateTime CreatedAt)
{
    public static ProductDto From(Product product) => new(
        product.Id,
        product.Sku,
        product.Name,
        product.Description,
        product.Category,
        product.Brand,
        product.Price,
        product.Stock,
        product.Rating,
        product.Tags,
        product.IsActive,
        product.CreatedAt);
}

public sealed record ProductPage(
    IReadOnlyList<ProductDto> Items,
    long Total,
    int Page,
    int PageSize,
    string Mode,
    double TookMs,
    string IndexHint);

public sealed record CategoryCount(string Category, long Count);

public sealed record CreateProductRequest(
    string Sku,
    string Name,
    string Description,
    string Category,
    string Brand,
    decimal Price,
    int Stock,
    List<string>? Tags);

public sealed record ReserveStockRequest(int Quantity);

public sealed record ReserveStockResponse(
    bool Success,
    string? Error,
    ProductDto? Product);

public sealed record SeedResponse(int Inserted, long Total, int SeedCount);

public sealed record QueryExplainResult(
    string Mode,
    long ExecutionTimeMillis,
    int TotalDocsExamined,
    int TotalKeysExamined,
    int NReturned,
    IReadOnlyList<string> PlanStages,
    string RawExplain);
