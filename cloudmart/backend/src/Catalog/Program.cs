using CloudMart.BuildingBlocks.Chaos;
using CloudMart.BuildingBlocks.Hosting;
using CloudMart.BuildingBlocks.Mongo;
using CloudMart.BuildingBlocks.Observability;
using CloudMart.BuildingBlocks.Security;
using CloudMart.Catalog.Data;
using CloudMart.Catalog.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.AddCloudMartDefaults("catalog-service");
builder.Services.AddCloudMartJwtAuth(builder.Configuration);
builder.Services.AddCloudMartMongo(
    builder.Configuration,
    databaseName: "catalogdb",
    serviceName: "catalog",
    captureCommandText: builder.Configuration.GetValue("Mongo:CaptureCommandText", true));
builder.Services.AddCloudMartChaos();
builder.Services.AddSingleton<CatalogRepository>();

var app = builder.Build();

app.UseCloudMartDefaults("catalog-service");
app.UseCloudMartChaos();
app.MapCloudMartHealth("catalog-service");
app.MapCloudMartChaosEndpoints();
app.MapCatalogEndpoints();

await CatalogBootstrapper.InitializeAsync(app.Services, app.Configuration, app.Logger);

app.Run();
