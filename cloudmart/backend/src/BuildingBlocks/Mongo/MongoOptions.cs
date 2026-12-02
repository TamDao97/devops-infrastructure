namespace CloudMart.BuildingBlocks.Mongo;

public sealed class MongoOptions
{
    public const string SectionName = "Mongo";

    public string ConnectionString { get; set; } = "mongodb://localhost:27018";
    public string Database { get; set; } = string.Empty;
    public bool CaptureCommandText { get; set; } = true;
}
