using System.Net;
using System.Net.Http.Json;

namespace CloudMart.Orders.Clients;

public sealed class CatalogClient(HttpClient httpClient)
{
    public async Task<CatalogProduct?> GetProductAsync(string id, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"/internal/products/{id}", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<CatalogProduct>(cancellationToken);
    }

    public async Task<ReserveStockResponse> ReserveAsync(
        string id,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            $"/internal/products/{id}/reserve",
            new { quantity },
            cancellationToken);

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ReserveStockResponse>(cancellationToken)
            ?? new ReserveStockResponse(false, "Empty catalog response.", null);
    }

    public async Task ReleaseAsync(
        string id,
        int quantity,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            $"/internal/products/{id}/release",
            new { quantity },
            cancellationToken);

        response.EnsureSuccessStatusCode();
    }
}

public sealed record CatalogProduct(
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
    DateTime CreatedAt);

public sealed record ReserveStockResponse(bool Success, string? Error, CatalogProduct? Product);
