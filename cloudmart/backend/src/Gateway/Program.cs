using System.Diagnostics;
using System.Threading.RateLimiting;
using CloudMart.BuildingBlocks.Hosting;
using CloudMart.BuildingBlocks.Observability;
using CloudMart.BuildingBlocks.Security;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

builder.AddCloudMartDefaults("api-gateway");
builder.Services.AddCloudMartJwtAuth(builder.Configuration);
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? ["http://localhost:4200", "http://localhost:8088"];

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders("X-Trace-Id", "X-Request-Id", "X-Chaos-Injected", "X-CF-Ray");
    });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"auth:{ClientKey(context)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: $"global:{ClientKey(context)}",
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 300,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "application/problem+json";
        context.HttpContext.Response.Headers["Retry-After"] = "30";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            type = "https://httpstatuses.com/429",
            title = "Too Many Requests",
            status = 429,
            detail = "Gateway rate limit exceeded. Retry later or tune the partition in tests.",
            traceId = Activity.Current?.TraceId.ToString()
        }, cancellationToken);
    };
});

var app = builder.Build();

app.UseCloudMartDefaults("api-gateway");

app.Use(async (context, next) =>
{
    var cloudflareRay = context.Request.Headers["CF-Ray"].FirstOrDefault();
    if (!string.IsNullOrWhiteSpace(cloudflareRay))
    {
        Activity.Current?.SetTag("cloudflare.ray", cloudflareRay);
        context.Response.Headers["X-CF-Ray"] = cloudflareRay;
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";

    await next();
});

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/", () => Results.Ok(new
{
    service = "cloudmart-api-gateway",
    status = "ok",
    docs = "/health/live",
    routes = new[] { "/api/auth", "/api/products", "/api/orders", "/api/notifications" }
}));

app.MapCloudMartHealth("api-gateway");
app.MapReverseProxy();

app.Run();

static string ClientKey(HttpContext context)
{
    // Cloudflare overwrites CF-Connecting-IP at the edge. Direct access to the
    // origin port should be disabled in production (only the tunnel should reach it).
    return context.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
        ?? context.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim()
        ?? context.Connection.RemoteIpAddress?.ToString()
        ?? "unknown";
}
