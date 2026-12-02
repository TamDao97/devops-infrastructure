using System.Diagnostics;
using CloudMart.BuildingBlocks.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Serilog;
using Serilog.Enrichers.Span;
using Serilog.Formatting.Compact;
using Serilog.Sinks.OpenTelemetry;

namespace CloudMart.BuildingBlocks.Observability;

public static class ServiceDefaults
{
    public const string ServiceVersion = "1.0.0";

    /// <summary>
    /// Shared observability + problem-details setup for every process in the lab.
    /// Traces/metrics/logs are only exported when an endpoint is configured, so
    /// local `dotnet run` still works without the collector.
    /// </summary>
    public static WebApplicationBuilder AddCloudMartDefaults(
        this WebApplicationBuilder builder,
        string serviceName)
    {
        var configuration = builder.Configuration;
        var environmentName = builder.Environment.EnvironmentName;
        var traceEndpoint = configuration["Observability:OtlpEndpoint"];
        var logsEndpoint = configuration["Observability:LogsEndpoint"];

        builder.Services.AddProblemDetails();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddHealthChecks();

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.Hosting.Lifetime", Serilog.Events.LogEventLevel.Information)
            .Enrich.FromLogContext()
            .Enrich.WithSpan()
            .Enrich.WithProperty("service.name", serviceName)
            .Enrich.WithProperty("deployment.environment", environmentName)
            .WriteTo.Console(new CompactJsonFormatter())
            .CreateLogger();

        builder.Host.UseSerilog((context, services, loggerConfiguration) =>
        {
            loggerConfiguration
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.WithSpan()
                .Enrich.WithProperty("service.name", serviceName)
                .Enrich.WithProperty("deployment.environment", context.HostingEnvironment.EnvironmentName)
                .WriteTo.Console(new CompactJsonFormatter());

            if (!string.IsNullOrWhiteSpace(logsEndpoint))
            {
                loggerConfiguration.WriteTo.OpenTelemetry(options =>
                {
                    options.Endpoint = logsEndpoint;
                    options.Protocol = OtlpProtocol.HttpProtobuf;
                    options.ResourceAttributes = new Dictionary<string, object>
                    {
                        ["service.name"] = serviceName,
                        ["service.namespace"] = CloudMartDiagnostics.ServiceNamespace,
                        ["service.version"] = ServiceVersion,
                        ["deployment.environment"] = context.HostingEnvironment.EnvironmentName
                    };
                });
            }
        });

        var otel = builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource
                .AddService(
                    serviceName,
                    serviceNamespace: CloudMartDiagnostics.ServiceNamespace,
                    serviceVersion: ServiceVersion)
                .AddAttributes(new Dictionary<string, object>
                {
                    ["deployment.environment"] = environmentName,
                    ["service.instance.id"] = Environment.MachineName
                }));

        otel.WithTracing(tracing =>
        {
            tracing
                .SetSampler(new AlwaysOnSampler())
                .AddSource(CloudMartDiagnostics.ActivitySource.Name)
                .AddSource("MongoDB.Driver.Core.Extensions.DiagnosticSources")
                .AddSource("Yarp.ReverseProxy")
                .AddSource("Polly")
                .AddAspNetCoreInstrumentation(options =>
                {
                    options.RecordException = true;
                    options.Filter = context =>
                        !context.Request.Path.StartsWithSegments("/health") &&
                        !context.Request.Path.StartsWithSegments("/internal/chaos");
                })
                .AddHttpClientInstrumentation(options =>
                {
                    options.RecordException = true;
                    options.FilterHttpRequestMessage = request =>
                        request.RequestUri?.AbsolutePath.StartsWith("/health", StringComparison.OrdinalIgnoreCase) != true;
                });

            if (!string.IsNullOrWhiteSpace(traceEndpoint))
            {
                tracing.AddOtlpExporter(options =>
                {
                    options.Endpoint = new Uri(traceEndpoint);
                    options.Protocol = OtlpExportProtocol.Grpc;
                    options.TimeoutMilliseconds = 10_000;
                });
            }
        });

        otel.WithMetrics(metrics =>
        {
            metrics
                .AddMeter(
                    "CloudMart",
                    "Microsoft.AspNetCore.Hosting",
                    "Microsoft.AspNetCore.Server.Kestrel",
                    "System.Net.Http",
                    "System.Runtime",
                    "Polly")
                .AddRuntimeInstrumentation()
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation();

            if (!string.IsNullOrWhiteSpace(traceEndpoint))
            {
                metrics.AddOtlpExporter(options =>
                {
                    options.Endpoint = new Uri(traceEndpoint);
                    options.Protocol = OtlpExportProtocol.Grpc;
                    options.TimeoutMilliseconds = 10_000;
                });
            }
        });

        return builder;
    }

    public static WebApplication UseCloudMartDefaults(this WebApplication app, string serviceName)
    {
        app.UseMiddleware<CorrelationMiddleware>();

        app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate =
                "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";
            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                diagnosticContext.Set("http.request.method", httpContext.Request.Method);
                diagnosticContext.Set("url.path", httpContext.Request.Path.Value);
                diagnosticContext.Set("http.response.status_code", httpContext.Response.StatusCode);
                diagnosticContext.Set("client.ip", httpContext.Connection.RemoteIpAddress?.ToString());
                diagnosticContext.Set("user_agent.original", httpContext.Request.Headers.UserAgent.ToString());
            };
        });

        app.UseExceptionHandler(errorApp =>
        {
            errorApp.Run(async context =>
            {
                var feature = context.Features.Get<IExceptionHandlerFeature>();
                var exception = feature?.Error;
                var logger = context.RequestServices
                    .GetRequiredService<ILoggerFactory>()
                    .CreateLogger("CloudMart.UnhandledException");

                if (context.RequestAborted.IsCancellationRequested)
                {
                    // The caller is gone; do not log a downstream cascade as an application error.
                    logger.LogDebug("Request aborted by the client while processing {Path}", context.Request.Path);
                    return;
                }

                // Resilience failures are expected in a distributed system: report an accurate
                // gateway-style status instead of disguising them as application bugs (HTTP 500).
                var (status, title, detail) = exception switch
                {
                    BrokenCircuitException => (
                        StatusCodes.Status503ServiceUnavailable,
                        "Service Unavailable",
                        "A downstream dependency is unavailable because its circuit breaker is open. Retry shortly."),
                    TimeoutRejectedException => (
                        StatusCodes.Status504GatewayTimeout,
                        "Gateway Timeout",
                        "A downstream dependency did not respond before the timeout."),
                    HttpRequestException => (
                        StatusCodes.Status502BadGateway,
                        "Bad Gateway",
                        "A downstream dependency returned an invalid response."),
                    TaskCanceledException => (
                        StatusCodes.Status504GatewayTimeout,
                        "Gateway Timeout",
                        "The request was cancelled before it completed."),
                    _ => (
                        StatusCodes.Status500InternalServerError,
                        "Internal Server Error",
                        app.Environment.IsDevelopment()
                            ? exception?.Message
                            : "An unexpected error occurred. Use the trace id to find the request.")
                };

                if (status != StatusCodes.Status500InternalServerError)
                {
                    logger.LogWarning(
                        "Downstream failure while processing {Path}: {ExceptionType} -> {StatusCode}",
                        context.Request.Path, exception?.GetType().Name, status);
                }
                else
                {
                    logger.LogError(exception, "Unhandled exception while processing {Path}", context.Request.Path);
                }

                var traceId = Activity.Current?.TraceId.ToString();
                var problem = new ProblemDetails
                {
                    Title = title,
                    Status = status,
                    Detail = detail,
                    Instance = context.Request.Path
                };
                problem.Extensions["traceId"] = traceId;
                problem.Extensions["service"] = serviceName;

                context.Response.StatusCode = status;
                context.Response.ContentType = "application/problem+json";
                await context.Response.WriteAsJsonAsync(problem);
            });
        });

        return app;
    }
}
