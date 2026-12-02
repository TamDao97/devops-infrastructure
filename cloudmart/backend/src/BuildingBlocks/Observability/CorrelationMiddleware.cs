using System.Diagnostics;
using Serilog.Context;

namespace CloudMart.BuildingBlocks.Observability;

/// <summary>
/// Ensures every HTTP request has a stable request id, exposes the W3C trace id
/// to clients, and enriches structured logs with both values.
/// </summary>
public sealed class CorrelationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var requestId = context.Request.Headers["X-Request-Id"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(requestId))
        {
            requestId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        }

        context.TraceIdentifier = requestId;
        context.Response.Headers["X-Request-Id"] = requestId;

        var traceId = Activity.Current?.TraceId.ToString();
        if (!string.IsNullOrWhiteSpace(traceId))
        {
            context.Response.Headers["X-Trace-Id"] = traceId;
        }

        Activity.Current?.SetTag("request.id", requestId);

        using (LogContext.PushProperty("request_id", requestId))
        using (LogContext.PushProperty("trace_id", traceId))
        {
            await next(context);
        }
    }
}
