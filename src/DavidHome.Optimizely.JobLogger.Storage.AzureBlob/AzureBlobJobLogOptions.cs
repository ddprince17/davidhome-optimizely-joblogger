namespace DavidHome.Optimizely.JobLogger.Storage.AzureBlob;

public sealed class AzureBlobJobLogOptions
{
    public const string DefaultName = "AzureBlob";
    public const string SectionName = "DavidHome:JobLogger:AzureBlob";
    /// <summary>Defaults to the local Azurite emulator. ServiceUri takes precedence when supplied.</summary>
    public string ConnectionString { get; set; } = "UseDevelopmentStorage=true";
    public Uri? ServiceUri
    {
        get; set;
    }
    public string ContainerName { get; set; } = "dhjoblogs";
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan StaleRunTimeout { get; set; } = TimeSpan.FromMinutes(2);
}
