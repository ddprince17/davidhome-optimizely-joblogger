using Azure.Storage.Blobs;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Storage.AzureBlob;
using Microsoft.Extensions.Azure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

public static class AzureBlobJobLoggerBuilderExtensions
{
    public static JobLoggerBuilder AddAzureBlobStorage(this JobLoggerBuilder builder, Action<AzureBlobJobLogOptions>? configure = null, string name = AzureBlobJobLogOptions.DefaultName)
    {
        ConfigureStorage(builder, configure, name);
        var clientName = $"DavidHomeJobLogger:{name}";
        builder.Services.AddAzureClients(clients =>
        {
            clients.AddClient<BlobServiceClient, BlobClientOptions>((options, credential, serviceProvider) =>
            {
                var settings = serviceProvider.GetRequiredService<IOptionsMonitor<AzureBlobJobLogOptions>>().Get(name);
                if (settings.ServiceUri is not null)
                {
                    return new BlobServiceClient(settings.ServiceUri, credential, options);
                }

                return new BlobServiceClient(settings.ConnectionString, options);
            }).WithName(clientName);
        });
        builder.Services.AddSingleton<IJobLogStorage>(serviceProvider => new AzureBlobJobLogStorage(name, serviceProvider.GetRequiredService<IAzureClientFactory<BlobServiceClient>>().CreateClient(clientName), serviceProvider.GetRequiredService<IOptionsMonitor<AzureBlobJobLogOptions>>().Get(name), serviceProvider.GetRequiredService<TimeProvider>()));
        return builder;
    }

    /// <summary>Accepts the application's root configuration. All provider settings live under DavidHome:JobLogger:AzureBlob.</summary>
    public static JobLoggerBuilder AddAzureBlobStorage(this JobLoggerBuilder builder, IConfiguration configuration, string name = AzureBlobJobLogOptions.DefaultName)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var configured = new JobLoggerBuilder(builder.Services, configuration);
        configured.AddAzureBlobStorage(name: name);
        return builder;
    }

    public static JobLoggerBuilder AddAzureBlobStorage(this JobLoggerBuilder builder, BlobServiceClient client, Action<AzureBlobJobLogOptions>? configure = null, string name = AzureBlobJobLogOptions.DefaultName)
    {
        ArgumentNullException.ThrowIfNull(client);
        ConfigureStorage(builder, configure, name);
        builder.Services.AddSingleton<IJobLogStorage>(serviceProvider => new AzureBlobJobLogStorage(name, client, serviceProvider.GetRequiredService<IOptionsMonitor<AzureBlobJobLogOptions>>().Get(name), serviceProvider.GetRequiredService<TimeProvider>()));
        return builder;
    }

    private static void ConfigureStorage(JobLoggerBuilder builder, Action<AzureBlobJobLogOptions>? configure, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var sectionName = name.Equals(AzureBlobJobLogOptions.DefaultName, StringComparison.OrdinalIgnoreCase) ? AzureBlobJobLogOptions.SectionName : $"{AzureBlobJobLogOptions.SectionName}:{name}";
        builder.AddOptions(sectionName, configure, name).Validate(options => !string.IsNullOrWhiteSpace(options.ContainerName) && options.PollInterval > TimeSpan.Zero && options.StaleRunTimeout > options.PollInterval, "Invalid Azure Blob job log options.").Validate(options => options.ServiceUri is { IsAbsoluteUri: true } || (options.ServiceUri is null && !string.IsNullOrWhiteSpace(options.ConnectionString)), "Configure an absolute ServiceUri or a ConnectionString for Azure Blob job logs.").ValidateOnStart();
    }
}
