using DavidHome.Optimizely.JobLogger;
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

if (typeof(ReportScheduledJobBase<>).Assembly.GetType("DavidHome.Optimizely.JobLogger.ReportScheduledJobBase") is not null)
{
    throw new InvalidOperationException("The installed adapter still exposes an untyped scheduled job base.");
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
var audit = ActivatorUtilities.CreateInstance<StockCheckJob>(execution.ServiceProvider);
var summaries = await Task.WhenAll(Task.Run(job.Execute), Task.Run(audit.Execute));
var run = storage.Runs.Values.Single(r => r.JobType == typeof(ProductImportJob).FullName);
if (run.DisplayName != "Product import" || run.Outcome != JobRunOutcome.Succeeded ||
    !summaries[0].Contains("Imported 5 products.", StringComparison.Ordinal))
{
    throw new InvalidOperationException($"Unexpected sample result: {summaries[0]}");
}

var check = storage.Runs.Values.Single(r => r.JobType == typeof(StockCheckJob).FullName);
if (check.Outcome != JobRunOutcome.Succeeded || !summaries[1].Contains(check.Id.ToString(), StringComparison.Ordinal) ||
    !storage.Entries[check.Id].Any(e => e.Message == "Stock checked") ||
    storage.Runs.Values.Any(report => storage.Entries[report.Id].Any(e => e.Category != report.JobType)))
{
    throw new InvalidOperationException("The installed adapter did not isolate reports by job type.");
}

Console.WriteLine($"CMS {cmsVersion} / .NET {Environment.Version}: {run.DisplayName} and isolated stock check succeeded.");

static WebApplicationBuilder CreateSampleBuilder()
{
    var builder = WebApplication.CreateBuilder();
    builder.Configuration["DavidHome:JobLogger:ApplicationInsights:Enabled"] = "false";
    ExampleRegistration.AddJobReporting(builder.Services, builder.Configuration);
    return builder;
}

internal sealed class StockCheckJob(IJobLogger<StockCheckJob> logger) : ReportScheduledJobBase<StockCheckJob>(logger)
{
    protected override Task ExecuteJobAsync(CancellationToken cancellationToken)
    {
        Logger.LogInformation("Stock checked");
        return Task.CompletedTask;
    }
}

internal sealed class ViewerUrls : IJobLogUrlProvider
{
    public string GetViewerUrl(Guid runId, string storageName)
    {
        return $"/reports/{runId}";
    }
}
