using Azure.Storage.Blobs;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Storage.AzureBlob;
using Microsoft.Extensions.Azure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

public static class AzureBlobJobLoggerBuilderExtensions
{
    public static JobLoggerBuilder AddAzureBlobStorage(this JobLoggerBuilder builder, IConfiguration configuration, string name = "AzureBlob")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        builder.Services.AddOptions<AzureBlobJobLogOptions>(name).Bind(configuration)
            .Validate(o => !string.IsNullOrWhiteSpace(o.ContainerName) && o.PollInterval > TimeSpan.Zero && o.StaleRunTimeout > o.PollInterval,
                "Invalid Azure Blob job log options.").ValidateOnStart();
        var clientName = $"DavidHomeJobLogger:{name}";
        builder.Services.AddAzureClients(clients => clients.AddBlobServiceClient(configuration).WithName(clientName));
        builder.Services.AddSingleton<IJobLogStorage>(sp => new AzureBlobJobLogStorage(name,
            sp.GetRequiredService<IAzureClientFactory<BlobServiceClient>>().CreateClient(clientName),
            sp.GetRequiredService<IOptionsMonitor<AzureBlobJobLogOptions>>().Get(name), sp.GetRequiredService<TimeProvider>()));
        return builder;
    }

    public static JobLoggerBuilder AddAzureBlobStorage(this JobLoggerBuilder builder, BlobServiceClient client,
        Action<AzureBlobJobLogOptions>? configure = null, string name = "AzureBlob")
    {
        var options = new AzureBlobJobLogOptions();
        configure?.Invoke(options);
        builder.Services.AddSingleton<IJobLogStorage>(sp => new AzureBlobJobLogStorage(name, client, options, sp.GetRequiredService<TimeProvider>()));
        return builder;
    }
}
