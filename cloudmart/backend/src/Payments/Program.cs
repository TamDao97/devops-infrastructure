using CloudMart.BuildingBlocks.Chaos;
using CloudMart.BuildingBlocks.Hosting;
using CloudMart.BuildingBlocks.Mongo;
using CloudMart.BuildingBlocks.Observability;
using CloudMart.Payments.Data;
using CloudMart.Payments.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddCloudMartDefaults("payment-service");
builder.Services.AddCloudMartMongo(
    builder.Configuration,
    databaseName: "paymentsdb",
    serviceName: "payment",
    captureCommandText: builder.Configuration.GetValue("Mongo:CaptureCommandText", true));
builder.Services.AddCloudMartChaos();
builder.Services.AddSingleton<PaymentRepository>();

var app = builder.Build();

app.UseCloudMartDefaults("payment-service");
app.UseCloudMartChaos();
app.MapCloudMartHealth("payment-service");
app.MapCloudMartChaosEndpoints();
app.MapPaymentEndpoints();

await using (var scope = app.Services.CreateAsyncScope())
{
    var repository = scope.ServiceProvider.GetRequiredService<PaymentRepository>();
    await repository.EnsureIndexesAsync();
}

app.Run();
