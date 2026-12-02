using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CloudMart.BuildingBlocks.Chaos;

public static class ChaosExtensions
{
    public static IServiceCollection AddCloudMartChaos(this IServiceCollection services)
    {
        services.AddSingleton<ChaosState>();
        return services;
    }

    public static IApplicationBuilder UseCloudMartChaos(this IApplicationBuilder app)
    {
        return app.UseMiddleware<ChaosMiddleware>();
    }

    public static WebApplication MapCloudMartChaosEndpoints(this WebApplication app)
    {
        app.MapGet("/internal/chaos", (ChaosState state) => Results.Ok(state.Snapshot()));

        app.MapPost("/internal/chaos", (ChaosRequest request, ChaosState state) =>
        {
            state.Apply(request);
            return Results.Ok(state.Snapshot());
        });

        app.MapDelete("/internal/chaos", (ChaosState state) =>
        {
            state.Apply(new ChaosRequest(Reset: true));
            return Results.Ok(state.Snapshot());
        });

        return app;
    }
}

public sealed class ChaosMiddleware(RequestDelegate next, ILogger<ChaosMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, ChaosState state)
    {
        if (context.Request.Path.StartsWithSegments("/health") ||
            context.Request.Path.StartsWithSegments("/internal/chaos"))
        {
            await next(context);
            return;
        }

        var decision = state.Evaluate();

        if (decision.Fail)
        {
            logger.LogWarning("Chaos fault injected: {ChaosType} on {Path}", decision.Kind, context.Request.Path);
            Activity.Current?.SetTag("chaos.injected", true);
            Activity.Current?.AddEvent(new ActivityEvent("chaos.injected",
                tags: new ActivityTagsCollection { ["chaos.type"] = decision.Kind }));

            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers["Retry-After"] = "1";
            context.Response.Headers["X-Chaos-Injected"] = decision.Kind ?? "error";
            await context.Response.WriteAsJsonAsync(new ProblemDetails
            {
                Title = "Service Unavailable",
                Status = StatusCodes.Status503ServiceUnavailable,
                Detail = "A lab chaos fault was injected. This is intentional.",
                Instance = context.Request.Path,
                Extensions =
                {
                    ["traceId"] = Activity.Current?.TraceId.ToString(),
                    ["chaosType"] = decision.Kind
                }
            });
            return;
        }

        if (decision.LatencyMs > 0)
        {
            logger.LogWarning("Chaos latency injected: {LatencyMs}ms on {Path}",
                decision.LatencyMs, context.Request.Path);
            Activity.Current?.SetTag("chaos.latency_ms", decision.LatencyMs);
            context.Response.Headers["X-Chaos-Injected"] = "latency";
            await Task.Delay(decision.LatencyMs, context.RequestAborted);
        }

        await next(context);
    }
}
