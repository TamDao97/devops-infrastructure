using CloudMart.BuildingBlocks.Chaos;
using CloudMart.BuildingBlocks.Hosting;
using CloudMart.BuildingBlocks.Messaging;
using CloudMart.BuildingBlocks.Mongo;
using CloudMart.BuildingBlocks.Observability;
using CloudMart.BuildingBlocks.Security;
using CloudMart.Notifications.Data;
using CloudMart.Notifications.Endpoints;
using CloudMart.Notifications.Messaging;

var builder = WebApplication.CreateBuilder(args);

builder.AddCloudMartDefaults("notification-service");
builder.Services.AddCloudMartJwtAuth(builder.Configuration);
builder.Services.AddCloudMartMongo(
    builder.Configuration,
    databaseName: "notificationsdb",
    serviceName: "notifications",
    captureCommandText: builder.Configuration.GetValue("Mongo:CaptureCommandText", true));
builder.Services.AddCloudMartChaos();
builder.Services.AddCloudMartRabbitMq(builder.Configuration, "cloudmart-notifications");
builder.Services.AddSingleton<NotificationRepository>();
builder.Services.AddHostedService<NotificationConsumer>();

var app = builder.Build();

app.UseCloudMartDefaults("notification-service");
app.UseCloudMartChaos();
app.UseAuthentication();
app.UseAuthorization();
app.MapCloudMartHealth("notification-service");
app.MapCloudMartChaosEndpoints();
app.MapNotificationEndpoints();

await using (var scope = app.Services.CreateAsyncScope())
{
    var repository = scope.ServiceProvider.GetRequiredService<NotificationRepository>();
    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            await repository.EnsureIndexesAsync();
            break;
        }
        catch (Exception ex) when (attempt < 10)
        {
            app.Logger.LogWarning(ex, "Notification index creation attempt {Attempt} failed", attempt);
            await Task.Delay(TimeSpan.FromSeconds(3));
        }
    }
}

app.Run();
