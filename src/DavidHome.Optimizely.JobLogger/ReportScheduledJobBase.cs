using System.Text.Encodings.Web;
using System.Reflection;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using EPiServer.Scheduler;
using Microsoft.Extensions.Logging;
#if CMS12
using ScheduledJobAttribute = EPiServer.PlugIn.ScheduledPlugInAttribute;
#endif

namespace DavidHome.Optimizely.JobLogger;

public abstract class ReportScheduledJobBase : ScheduledJobBase
{
    private int _executed;
    protected ReportScheduledJobBase(IJobLogger logger)
    {
        Logger = logger;
        IsStoppable = true;
    }

    protected IJobLogger Logger
    {
        get;
    }

    protected CancellationToken CancellationToken
    {
        get
        {
            return Logger.CancellationToken;
        }
    }

    protected virtual string JobDisplayName
    {
        get
        {
            return GetType().GetCustomAttribute<ScheduledJobAttribute>()?.DisplayName ?? GetType().Name;
        }
    }

    /// <summary>Await all child work and pass the token into I/O or check it in CPU-bound loops.</summary>
    protected abstract Task ExecuteJobAsync(CancellationToken cancellationToken);
    public sealed override string Execute()
    {
        return Interlocked.Exchange(ref _executed, 1) != 0 ? throw new InvalidOperationException("Create a fresh scoped job instance for every execution.") : ExecuteReportAsync().GetAwaiter().GetResult();
    }

    public sealed override void Stop()
    {
        Logger.Execution.RequestCancellation();
    }

    private Task<string> ExecuteReportAsync()
    {
        return Logger.Execution.RunInOperationAsync(GetType(), _ => ExecuteWithinOperationAsync(), ScheduledJobId == Guid.Empty ? null : ScheduledJobId, JobDisplayName);
    }

    private async Task<string> ExecuteWithinOperationAsync()
    {
        Exception? failure = null;
        var outcome = JobRunOutcome.Succeeded;
        try
        {
            var url = HtmlEncoder.Default.Encode(Logger.Execution.GetViewerUrl());
            try
            {
                OnStatusChanged($"<a href=\"{url}\" target=\"_blank\" rel=\"noopener\">View live job logs</a>");
            }
            catch (Exception exception)
            {
                TryLog(() => Logger.LogWarning(exception, "Could not publish the live log link."));
            }

            await Task.Factory.StartNew(() => ExecuteJobAsync(CancellationToken), CancellationToken, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap().ConfigureAwait(false);
            CancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (CancellationToken.IsCancellationRequested)
        {
            outcome = JobRunOutcome.Cancelled;
            TryLog(() => Logger.LogInformation("Execution stopped after cancellation was requested."));
        }
        catch (Exception exception)
        {
            outcome = JobRunOutcome.Failed;
            failure = exception;
            TryLog(() => Logger.LogError(exception, "Unhandled job execution failure."));
        }

        var report = await Logger.Execution.CompleteAsync(outcome, failure?.Message ?? (outcome == JobRunOutcome.Cancelled ? "Execution cancelled." : "Execution completed.")).ConfigureAwait(false);
        var summary = string.Join("<br />", (report.Summary ?? string.Empty).Split('\n').Select(line => HtmlEncoder.Default.Encode(line.TrimEnd('\r'))));
        foreach (var storage in report.StorageResults)
        {
            var url = HtmlEncoder.Default.Encode(Logger.Execution.GetViewerUrl(storage.Name));
            summary += $"<br /><a href=\"{url}\" target=\"_blank\" rel=\"noopener\">View logs ({HtmlEncoder.Default.Encode(storage.Name)})</a>";
        }

        // Throw after reporting so CMS records Failed, rather than a successful string result.
        if (report.Outcome == JobRunOutcome.Failed)
        {
            throw new JobExecutionException(summary, failure);
        }

        return summary;
    }

    private static void TryLog(Action action)
    {
        try
        {
            action();
        }
        catch
        { /* The report logger captures before forwarding to an external Microsoft logger. */
        }
    }
}

public abstract class ReportScheduledJobBase<TJob>(IJobLogger<TJob> logger) : ReportScheduledJobBase(logger)
{
    protected new IJobLogger<TJob> Logger { get; } = logger;
}

public sealed class JobExecutionException(string summary, Exception? innerException = null) : Exception(summary, innerException)
{
}
