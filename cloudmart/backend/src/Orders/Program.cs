using CloudMart.BuildingBlocks.Chaos;
using CloudMart.BuildingBlocks.Hosting;
using CloudMart.BuildingBlocks.Messaging;
using CloudMart.BuildingBlocks.Mongo;
using CloudMart.BuildingBlocks.Observability;
using CloudMart.BuildingBlocks.Security;
using CloudMart.Orders.Clients;
using CloudMart.Orders.Data;
using CloudMart.Orders.Endpoints;
using CloudMart.Orders.Messaging;
using CloudMart.Orders.Services;
using Microsoft.Extensions.Http.Resilience;
using Polly;

var builder = WebApplication.CreateBuilder(args);

builder.AddCloudMartDefaults("order-service");
builder.Services.AddCloudMartJwtAuth(builder.Configuration);
builder.Services.AddCloudMartMongo(
    builder.Configuration,
    databaseName: "ordersdb",
    serviceName: "orders",
    captureCommandText: builder.Configuration.GetValue("Mongo:CaptureCommandText", true));
builder.Services.AddCloudMartChaos();
builder.Services.AddCloudMartRabbitMq(builder.Configuration, "cloudmart-orders");
builder.Services.AddSingleton<OrderRepository>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddSingleton<OrderEventPublisher>();
builder.Services.AddHostedService<OutboxDispatcher>();

var catalogBaseUrl = builder.Configuration["Services:CatalogBaseUrl"] ?? "http://localhost:5082";
var paymentBaseUrl = builder.Configuration["Services:PaymentBaseUrl"] ?? "http://localhost:5084";

builder.Services.AddHttpClient<CatalogClient>(client =>
    {
        client.BaseAddress = new Uri(catalogBaseUrl);
        client.DefaultRequestHeaders.Add("X-Caller", "order-service");
    })
    .AddStandardResilienceHandler(options =>
    {
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(6);
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(250);
        options.Retry.BackoffType = DelayBackoffType.Exponential;
        options.Retry.UseJitter = true;
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
        options.CircuitBreaker.MinimumThroughput = 5;
        options.CircuitBreaker.FailureRatio = 0.5;
    });

builder.Services.AddHttpClient<PaymentClient>(client =>
    {
        client.BaseAddress = new Uri(paymentBaseUrl);
        client.DefaultRequestHeaders.Add("X-Caller", "order-service");
    })
    .AddStandardResilienceHandler(options =>
    {
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(6);
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(2);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(250);
        options.Retry.BackoffType = DelayBackoffType.Exponential;
        options.Retry.UseJitter = true;
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(10);
        options.CircuitBreaker.MinimumThroughput = 5;
        options.CircuitBreaker.FailureRatio = 0.5;
    });

var app = builder.Build();

app.UseCloudMartDefaults("order-service");
app.UseCloudMartChaos();
app.UseAuthentication();
app.UseAuthorization();
app.MapCloudMartHealth("order-service");
app.MapCloudMartChaosEndpoints();
app.MapOrderEndpoints();

await using (var scope = app.Services.CreateAsyncScope())
{
    var repository = scope.ServiceProvider.GetRequiredService<OrderRepository>();
    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            await repository.EnsureIndexesAsync();
            break;
        }
        catch (Exception ex) when (attempt < 10)
        {
            app.Logger.LogWarning(ex, "Order index creation attempt {Attempt} failed", attempt);
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
}

app.Run();
