using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace CloudMart.BuildingBlocks.Hosting;

public static class HealthEndpointExtensions
{
    public static WebApplication MapCloudMartHealth(this WebApplication app, string serviceName)
    {
        app.MapGet("/health/live", () => Results.Ok(new
        {
            status = "live",
            service = serviceName,
            timestamp = DateTimeOffset.UtcNow
        }));

        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready"),
            ResponseWriter = async (context, report) =>
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new
                {
                    status = report.Status.ToString(),
                    service = serviceName,
                    totalDurationMs = report.TotalDuration.TotalMilliseconds,
                    checks = report.Entries.Select(entry => new
                    {
                        name = entry.Key,
                        status = entry.Value.Status.ToString(),
                        durationMs = entry.Value.Duration.TotalMilliseconds,
                        description = entry.Value.Description
                    })
                });
            }
        });

        return app;
    }
}
