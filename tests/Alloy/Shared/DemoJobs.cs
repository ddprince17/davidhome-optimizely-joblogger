using System.Globalization;
using Alloy.Models.Pages;
using DavidHome.Optimizely.JobLogger;
using DavidHome.Optimizely.JobLogger.Contracts;
#if NET8_0
using JobRegistration = EPiServer.PlugIn.ScheduledPlugInAttribute;
#else
using JobRegistration = EPiServer.Scheduler.ScheduledJobAttribute;
#endif

namespace Alloy;

[JobRegistration(DisplayName = "Alloy inventory audit", GUID = Id, DefaultEnabled = true)]
public sealed class InventoryAudit(IJobLogger<InventoryAudit> logger, IContentLoader content) : ReportScheduledJobBase<InventoryAudit>(logger)
{
    public const string Id = "81156089-d3ad-4354-a7d2-ce4e53560901";

    internal static StartPage GetStartPage(IContentLoader loader) =>
        loader.GetChildren<StartPage>(ContentReference.RootPage, CultureInfo.GetCultureInfo("en")).Single();

    protected override async Task ExecuteJobAsync(CancellationToken cancellationToken)
    {
        var start = GetStartPage(content);
        Logger.LogInformation("Inventory scan started for {StartPage}", start.Name);
        Logger.LogWarning("Review stock threshold");
        Logger.LogError("Rejected inventory row");
        var release = Environment.GetEnvironmentVariable("JOBLOGGER_RELEASE_FILE")
            ?? throw new InvalidOperationException("The runner must supply a release file path.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        var checkpointLogged = false;
        while (!File.Exists(release))
        {
            if (!checkpointLogged && File.Exists(release + ".checkpoint"))
            {
                Logger.LogInformation("Inventory checkpoint reached");
                checkpointLogged = true;
            }

            await Task.Delay(100, timeout.Token);
        }

        Logger.LogInformation("Inventory scan finished");
        Logger.SummaryTemplate = "Alloy inventory verified";
    }
}

[JobRegistration(DisplayName = "Alloy failed audit", GUID = Id, DefaultEnabled = true)]
public sealed class FailedAudit(IJobLogger<FailedAudit> logger) : ReportScheduledJobBase<FailedAudit>(logger)
{
    public const string Id = "0a381c4e-41dd-437e-844a-8a52861681fa";

    protected override Task ExecuteJobAsync(CancellationToken cancellationToken)
    {
        throw new InvalidOperationException("Alloy audit failure <em>row 7</em>");
    }
}
