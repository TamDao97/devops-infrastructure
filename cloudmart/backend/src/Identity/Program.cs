using CloudMart.BuildingBlocks.Chaos;
using CloudMart.BuildingBlocks.Hosting;
using CloudMart.BuildingBlocks.Mongo;
using CloudMart.BuildingBlocks.Observability;
using CloudMart.BuildingBlocks.Security;
using CloudMart.Identity.Data;
using CloudMart.Identity.Endpoints;
using CloudMart.Identity.Services;

var builder = WebApplication.CreateBuilder(args);

builder.AddCloudMartDefaults("identity-service");
builder.Services.AddCloudMartJwtAuth(builder.Configuration);
builder.Services.AddCloudMartMongo(
    builder.Configuration,
    databaseName: "identitydb",
    serviceName: "identity",
    captureCommandText: builder.Configuration.GetValue("Mongo:CaptureCommandText", true));
builder.Services.AddCloudMartChaos();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddScoped<UserRepository>();

var app = builder.Build();

app.UseCloudMartDefaults("identity-service");
app.UseCloudMartChaos();
app.MapCloudMartHealth("identity-service");
app.MapCloudMartChaosEndpoints();
app.MapIdentityEndpoints();

await IdentitySeeder.SeedAsync(app.Services, app.Logger, app.Configuration);

app.Run();
