using Azure.Storage.Blobs;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Storage.AzureBlob;
using DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights;
using Microsoft.Extensions.Azure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
public sealed class ConfigurationTests
{
    [TestMethod]
    public void RegistrationWithoutConfigurationOrDelegatesUsesDefaults()
    {
        var services = new ServiceCollection();
        services.AddJobLoggerCore().AddAzureBlobStorage().AddApplicationInsightsOperations();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var core = provider.GetRequiredService<IOptions<JobLoggerOptions>>().Value;
        var blob = provider.GetRequiredService<IOptionsMonitor<AzureBlobJobLogOptions>>().Get(AzureBlobJobLogOptions.DefaultName);
        var telemetry = provider.GetRequiredService<IOptions<ApplicationInsightsJobOperationOptions>>().Value;
        Assert.AreEqual(LogLevel.Information, core.MinimumLevel);
        Assert.AreEqual(10_000, core.QueueCapacity);
        Assert.AreEqual(128, core.BatchSize);
        Assert.AreEqual(32_768, core.MaxEntryCharacters);
        Assert.AreEqual(TimeSpan.FromSeconds(1), core.FlushInterval);
        Assert.AreEqual(TimeSpan.FromSeconds(15), core.HeartbeatInterval);
        Assert.AreEqual(TimeSpan.FromSeconds(30), core.StorageOperationTimeout);
        Assert.AreEqual("dhjoblogs", blob.ContainerName);
        Assert.AreEqual("UseDevelopmentStorage=true", blob.ConnectionString);
        Assert.IsNull(blob.ServiceUri);
        Assert.AreEqual(TimeSpan.FromSeconds(1), blob.PollInterval);
        Assert.AreEqual(TimeSpan.FromMinutes(2), blob.StaleRunTimeout);
        Assert.IsTrue(telemetry.Enabled);
        Assert.IsTrue(telemetry.TrackExceptions);
        Assert.AreEqual("Scheduled job: ", telemetry.OperationNamePrefix);
        Assert.IsInstanceOfType<AzureBlobJobLogStorage>(provider.GetRequiredService<IJobLogStorage>());
        var client = provider.GetRequiredService<IAzureClientFactory<BlobServiceClient>>().CreateClient("DavidHomeJobLogger:AzureBlob");
        Assert.AreEqual("127.0.0.1", client.Uri.Host);
    }

    [TestMethod]
    public void ParameterlessRegistrationBindsAllSettingsUnderDavidHome()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["JobLogger:MinimumLevel"] = "Critical", ["DavidHome:JobLogger:MinimumLevel"] = "Debug", ["DavidHome:JobLogger:QueueCapacity"] = "32", ["DavidHome:JobLogger:BatchSize"] = "4", ["DavidHome:JobLogger:MaxEntryCharacters"] = "2048", ["DavidHome:JobLogger:FlushInterval"] = "00:00:00.005", ["DavidHome:JobLogger:HeartbeatInterval"] = "00:00:04", ["DavidHome:JobLogger:StorageOperationTimeout"] = "00:00:12", ["DavidHome:JobLogger:AzureBlob:ContainerName"] = "custom-reports", ["DavidHome:JobLogger:AzureBlob:ServiceUri"] = "https://example.blob.core.windows.net", ["DavidHome:JobLogger:AzureBlob:PollInterval"] = "00:00:03", ["DavidHome:JobLogger:AzureBlob:StaleRunTimeout"] = "00:05:00", ["DavidHome:JobLogger:ApplicationInsights:Enabled"] = "false", ["DavidHome:JobLogger:ApplicationInsights:TrackExceptions"] = "false", ["DavidHome:JobLogger:ApplicationInsights:OperationNamePrefix"] = "Import: " }).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddJobLoggerCore().AddAzureBlobStorage().AddApplicationInsightsOperations();
        using var provider = services.BuildServiceProvider();
        var core = provider.GetRequiredService<IOptions<JobLoggerOptions>>().Value;
        var blob = provider.GetRequiredService<IOptionsMonitor<AzureBlobJobLogOptions>>().Get(AzureBlobJobLogOptions.DefaultName);
        var telemetry = provider.GetRequiredService<IOptions<ApplicationInsightsJobOperationOptions>>().Value;
        Assert.AreEqual(LogLevel.Debug, core.MinimumLevel);
        Assert.AreEqual(32, core.QueueCapacity);
        Assert.AreEqual(4, core.BatchSize);
        Assert.AreEqual(2048, core.MaxEntryCharacters);
        Assert.AreEqual(TimeSpan.FromMilliseconds(5), core.FlushInterval);
        Assert.AreEqual(TimeSpan.FromSeconds(4), core.HeartbeatInterval);
        Assert.AreEqual(TimeSpan.FromSeconds(12), core.StorageOperationTimeout);
        Assert.AreEqual("custom-reports", blob.ContainerName);
        Assert.AreEqual(TimeSpan.FromSeconds(3), blob.PollInterval);
        Assert.AreEqual(TimeSpan.FromMinutes(5), blob.StaleRunTimeout);
        Assert.IsFalse(telemetry.Enabled);
        Assert.IsFalse(telemetry.TrackExceptions);
        Assert.AreEqual("Import: ", telemetry.OperationNamePrefix);
        var client = provider.GetRequiredService<IAzureClientFactory<BlobServiceClient>>().CreateClient("DavidHomeJobLogger:AzureBlob");
        Assert.AreEqual("example.blob.core.windows.net", client.Uri.Host);
    }

    [TestMethod]
    public void ExplicitRootConfigurationSupportsNamedDestinationsAndOptionalOverrides()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DavidHome:JobLogger:MinimumLevel"] = "Warning", ["DavidHome:JobLogger:AzureBlob:Primary:ContainerName"] = "primary-reports", ["DavidHome:JobLogger:AzureBlob:Primary:ServiceUri"] = "https://primary.blob.core.windows.net", ["DavidHome:JobLogger:AzureBlob:Archive:ContainerName"] = "archive-reports", ["DavidHome:JobLogger:AzureBlob:Archive:ServiceUri"] = "https://archive.blob.core.windows.net" }).Build();
        var services = new ServiceCollection();
        services.AddJobLoggerCore(configuration, options => options.MinimumLevel = LogLevel.Trace).AddAzureBlobStorage(name: "Primary").AddAzureBlobStorage(name: "Archive");
        using var provider = services.BuildServiceProvider();
        Assert.AreEqual(LogLevel.Trace, provider.GetRequiredService<IOptions<JobLoggerOptions>>().Value.MinimumLevel);
        var settings = provider.GetRequiredService<IOptionsMonitor<AzureBlobJobLogOptions>>();
        Assert.AreEqual("primary-reports", settings.Get("Primary").ContainerName);
        Assert.AreEqual("archive-reports", settings.Get("Archive").ContainerName);
        CollectionAssert.AreEquivalent(new[] { "Primary", "Archive" }, provider.GetServices<IJobLogStorage>().Select(storage => storage.Name).ToArray());
        var clients = provider.GetRequiredService<IAzureClientFactory<BlobServiceClient>>();
        Assert.AreEqual("primary.blob.core.windows.net", clients.CreateClient("DavidHomeJobLogger:Primary").Uri.Host);
        Assert.AreEqual("archive.blob.core.windows.net", clients.CreateClient("DavidHomeJobLogger:Archive").Uri.Host);
    }
}
