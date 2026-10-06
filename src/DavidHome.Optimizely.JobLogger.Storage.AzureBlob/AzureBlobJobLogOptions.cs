namespace DavidHome.Optimizely.JobLogger.Storage.AzureBlob;

public sealed class AzureBlobJobLogOptions
{
    public string ContainerName { get; set; } = "dhjoblogs";
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan StaleRunTimeout { get; set; } = TimeSpan.FromMinutes(2);
}
