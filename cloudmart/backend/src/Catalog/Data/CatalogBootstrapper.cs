using CloudMart.Catalog.Models;

namespace CloudMart.Catalog.Data;

public static class CatalogBootstrapper
{
    public static async Task InitializeAsync(
        IServiceProvider services,
        IConfiguration configuration,
        ILogger logger)
    {
        await using var scope = services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<CatalogRepository>();
        var seedCount = Math.Clamp(configuration.GetValue("Seed:ProductCount", 20_000), 1, 200_000);
        var reset = configuration.GetValue("Seed:Reset", false);

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                var existing = await repository.CountAsync();
                if (reset || existing == 0)
                {
                    logger.LogInformation(
                        "Seeding catalog with {Count} products (reset={Reset})",
                        seedCount,
                        reset);

                    var result = await repository.SeedAsync(seedCount, reset);
                    logger.LogInformation(
                        "Catalog seed finished. Inserted={Inserted}, Total={Total}",
                        result.Inserted,
                        result.Total);
                }
                else
                {
                    await repository.EnsureIndexesAsync();
                    logger.LogInformation("Catalog already contains {Count} products; indexes ensured", existing);
                }

                return;
            }
            catch (Exception ex) when (attempt < 10)
            {
                logger.LogWarning(ex, "Catalog bootstrap attempt {Attempt} failed; retrying in 3s", attempt);
                await Task.Delay(TimeSpan.FromSeconds(3));
            }
        }
    }
}
