using CloudMart.Identity.Models;

namespace CloudMart.Identity.Data;

public static class IdentitySeeder
{
    public static async Task SeedAsync(
        IServiceProvider services,
        ILogger logger,
        IConfiguration configuration)
    {
        var seedUsers = new (string Email, string DisplayName, string Password, string Role)[]
        {
            ("admin@cloudmart.local", "CloudMart Admin",
                configuration["Seed:AdminPassword"] ?? "Admin123!", "Admin"),
            ("customer@cloudmart.local", "Demo Customer",
                configuration["Seed:CustomerPassword"] ?? "Customer123!", "Customer")
        };

        await using var scope = services.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<UserRepository>();

        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                await repository.EnsureIndexesAsync();

                foreach (var seed in seedUsers)
                {
                    if (await repository.FindByEmailAsync(seed.Email) is not null)
                    {
                        continue;
                    }

                    await repository.InsertAsync(new User
                    {
                        Email = seed.Email,
                        DisplayName = seed.DisplayName,
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword(seed.Password, workFactor: 11),
                        Role = seed.Role
                    });

                    logger.LogInformation("Seeded identity user {Email} with role {Role}", seed.Email, seed.Role);
                }

                logger.LogInformation("Identity seed completed. Users={Count}", await repository.CountAsync());
                return;
            }
            catch (Exception ex) when (attempt < 10)
            {
                logger.LogWarning(ex, "Identity seed attempt {Attempt} failed; retrying in 3s", attempt);
                await Task.Delay(TimeSpan.FromSeconds(3));
            }
        }
    }
}
