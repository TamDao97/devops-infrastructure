using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using MongoDB.Driver;
using MongoDB.Driver.Core.Extensions.DiagnosticSources;

namespace CloudMart.BuildingBlocks.Mongo;

public static class MongoServiceCollectionExtensions
{
    public static IServiceCollection AddCloudMartMongo(
        this IServiceCollection services,
        IConfiguration configuration,
        string databaseName,
        string serviceName,
        bool captureCommandText = true)
    {
        var connectionString =
            configuration["Mongo:ConnectionString"]
            ?? configuration["MONGODB_URI"]
            ?? "mongodb://localhost:27018";

        var settings = MongoClientSettings.FromConnectionString(connectionString);
        settings.ApplicationName = $"cloudmart-{serviceName}";
        settings.ClusterConfigurator = cluster =>
        {
            cluster.Subscribe(new DiagnosticsActivityEventSubscriber(
                new InstrumentationOptions
                {
                    CaptureCommandText = captureCommandText
                }));
        };

        services.AddSingleton<IMongoClient>(_ => new MongoClient(settings));
        services.AddSingleton<IMongoDatabase>(sp =>
            sp.GetRequiredService<IMongoClient>().GetDatabase(databaseName));

        services.AddHealthChecks()
            .AddCheck<MongoHealthCheck>("mongodb", tags: ["ready"]);

        return services;
    }
}
