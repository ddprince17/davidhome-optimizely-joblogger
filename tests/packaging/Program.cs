using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Examples;
using DavidHome.Optimizely.JobLogger.Models;
using DavidHome.Optimizely.JobLogger.Services;
using DavidHome.Optimizely.JobLogger.Storage.AzureBlob;
using DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights;
using DavidHome.Optimizely.JobLogger.Tests;
using EPiServer.Scheduler;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

var cmsVersion = typeof(ScheduledJobBase).Assembly.GetName().Version!;
if (cmsVersion.Major != int.Parse(args[0]))
{
    throw new InvalidOperationException($"Loaded CMS {cmsVersion} on .NET {Environment.Version}.");
}

using (var configured = CreateSampleBuilder().Build())
using (var scope = configured.Services.CreateScope())
{
    var resolver = scope.ServiceProvider;
    if (resolver.GetRequiredService<IJobLogStorage>() is not AzureBlobJobLogStorage ||
        resolver.GetRequiredService<IJobOperationProvider>() is not ApplicationInsightsJobOperationProvider ||
        resolver.GetRequiredService<IJobLogUrlProvider>() is not CmsJobLogUrlProvider)
    {
        throw new InvalidOperationException("The installed packages did not register the sample's CMS, Azure and telemetry services.");
    }
}

// Run the compiled sample without an Azure account or a running CMS web server.
var storage = new TestStorage();
var runner = CreateSampleBuilder();
runner.Services.RemoveAll<IJobLogStorage>();
runner.Services.AddSingleton<IJobLogStorage>(storage);
runner.Services.AddSingleton<IJobLogUrlProvider, ViewerUrls>();
using var app = runner.Build();
using var execution = app.Services.CreateScope();
var job = ActivatorUtilities.CreateInstance<ProductImportJob>(execution.ServiceProvider);
var summary = job.Execute();
var run = storage.Runs.Values.Single();
if (run.DisplayName != "Product import" || run.Outcome != JobRunOutcome.Succeeded ||
    !summary.Contains("Imported 5 products.", StringComparison.Ordinal))
{
    throw new InvalidOperationException($"Unexpected sample result: {summary}");
}

Console.WriteLine($"CMS {cmsVersion} / .NET {Environment.Version}: {run.DisplayName} succeeded.");

static WebApplicationBuilder CreateSampleBuilder()
{
    var builder = WebApplication.CreateBuilder();
    builder.Configuration["DavidHome:JobLogger:ApplicationInsights:Enabled"] = "false";
    ExampleRegistration.AddJobReporting(builder.Services, builder.Configuration);
    return builder;
}

internal sealed class ViewerUrls : IJobLogUrlProvider
{
    public string GetViewerUrl(Guid runId, string storageName)
    {
        return $"/reports/{runId}";
    }
}
