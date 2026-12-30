using System.Reflection;
using System.Text.Encodings.Web;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using EPiServer.Scheduler;
using Microsoft.Extensions.Logging;
#if CMS12
using ScheduledJobAttribute = EPiServer.PlugIn.ScheduledPlugInAttribute;
#endif

namespace DavidHome.Optimizely.JobLogger;

/// <summary>Runs one stoppable CMS job and records a live and historical execution report.</summary>
/// <typeparam name="TJob">The concrete scheduled job type, also used by its participating services.</typeparam>
public abstract class ReportScheduledJobBase<TJob> : ScheduledJobBase
    where TJob : ReportScheduledJobBase<TJob>
{
    private int _executed;

    /// <summary>Initializes a job using the logger resolved in this execution's service scope.</summary>
    /// <param name="logger">The scoped logger for the concrete job type.</param>
    /// <exception cref="InvalidOperationException">The job specified another job's type argument.</exception>
    protected ReportScheduledJobBase(IJobLogger<TJob> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        // The recursive constraint alone still allows AnotherJob : ReportScheduledJobBase<SomeJob>.
        var jobType = GetType();
        if (jobType != typeof(TJob))
        {
            throw new InvalidOperationException($"{jobType.Name} must derive from ReportScheduledJobBase<{jobType.Name}> and use its own logger.");
        }

        Logger = logger;
        IsStoppable = true;
    }

    /// <summary>Gets the logger shared with services using the same job type in this scope.</summary>
    protected IJobLogger<TJob> Logger
    {
        get;
    }

    /// <summary>Gets the signal for a CMS stop request or application shutdown.</summary>
    protected CancellationToken CancellationToken
    {
        get
        {
            return Logger.CancellationToken;
        }
    }

    /// <summary>Gets the name shown in the Job logs execution list.</summary>
    protected virtual string JobDisplayName
    {
        get
        {
            return typeof(TJob).GetCustomAttribute<ScheduledJobAttribute>()?.DisplayName ?? typeof(TJob).Name;
        }
    }

    /// <summary>Performs the scheduled work. Await all child tasks before returning.</summary>
    /// <param name="cancellationToken">Pass this token to I/O and check it in CPU-bound loops.</param>
    /// <returns>A task that completes when the work has stopped.</returns>
    protected abstract Task ExecuteJobAsync(CancellationToken cancellationToken);

    /// <summary>Runs the job once and drains the log writers before reporting to CMS.</summary>
    /// <returns>The HTML summary for the scheduled job history.</returns>
    /// <exception cref="JobExecutionException">The job failed. Its message carries the summary to CMS.</exception>
    public sealed override string Execute()
    {
        if (Interlocked.Exchange(ref _executed, 1) != 0)
        {
            throw new InvalidOperationException("Create a fresh scoped job instance for every execution.");
        }

        // ScheduledJobBase exposes a synchronous entry point on both CMS versions.
        return Logger.Execution.RunInOperationAsync(typeof(TJob), ExecuteWithinOperationAsync,
            ScheduledJobId == Guid.Empty ? null : ScheduledJobId, JobDisplayName).GetAwaiter().GetResult();
    }

    /// <summary>Requests cooperative cancellation without interrupting final log persistence.</summary>
    public sealed override void Stop()
    {
        Logger.Execution.RequestCancellation();
    }

    private string? TryGetViewerUrl(string storageName)
    {
        try
        {
            return Logger.Execution.GetViewerUrl(storageName);
        }
        catch (Exception exception)
        {
            TryLog(() => Logger.LogWarning(exception, "Could not create a job log link for {Storage}.", storageName));
            return null;
        }
    }

    private void PublishLiveStatus()
    {
        var storage = Logger.Execution.Run!.StorageResults.FirstOrDefault(result => result.Succeeded);
        var url = storage is null ? null : TryGetViewerUrl(storage.Name);
        try
        {
            // CMS displays status as text. The admin script turns this path into a link.
            OnStatusChanged(url is null ? "Live job logs are unavailable." : $"View live job logs: {url}");
        }
        catch (Exception exception)
        {
            TryLog(() => Logger.LogWarning(exception, "Could not publish the live log link."));
        }
    }

    private async Task<string> ExecuteWithinOperationAsync(CancellationToken cancellationToken)
    {
        PublishLiveStatus();
        Exception? failure = null;
        var outcome = JobRunOutcome.Succeeded;
        try
        {
            await Task.Run(() => ExecuteJobAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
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

        var fallback = failure?.Message ?? (outcome == JobRunOutcome.Cancelled ? "Execution cancelled." : "Execution completed.");
        var report = await Logger.Execution.CompleteAsync(outcome, fallback).ConfigureAwait(false);
        var summary = FormatHistory(report);

        // Throw after reporting so CMS records Failed, rather than a successful string result.
        if (report.Outcome == JobRunOutcome.Failed)
        {
            throw new JobExecutionException(summary, failure);
        }

        return summary;
    }

    private string FormatHistory(JobRun report)
    {
        var lines = (report.Summary ?? report.Outcome.ToString()).ReplaceLineEndings("\n")
            .Split('\n').Select(HtmlEncoder.Default.Encode).ToList();
        foreach (var storage in report.StorageResults)
        {
            // Failed destinations are still named in the report. Only offer a link when
            // there is saved output to read, including partial logs after a write failure.
            if (!storage.Succeeded && storage.EntriesWritten == 0)
            {
                continue;
            }

            var url = TryGetViewerUrl(storage.Name);
            if (url is not null)
            {
                var label = storage.Succeeded ? "View logs" : "View partial logs";
                lines.Add($"<a href=\"{HtmlEncoder.Default.Encode(url)}\" target=\"_blank\" rel=\"noopener\">{label} ({HtmlEncoder.Default.Encode(storage.Name)})</a>");
            }
        }

        return string.Join("<br />", lines);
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

/// <summary>Marks an execution as failed while preserving its report in CMS history.</summary>
/// <param name="summary">The HTML-encoded history report with links to the logs.</param>
/// <param name="innerException">The original job failure, if any.</param>
public sealed class JobExecutionException(string summary, Exception? innerException = null) : Exception(summary)
{
    // CMS appends InnerException.Message as raw HTML after our encoded summary.
    // Keep the cause available to diagnostics without handing CMS a second message.
    /// <summary>Gets the original failure, if the job body threw an exception.</summary>
    public Exception? OriginalException { get; } = innerException;

    /// <inheritdoc />
    public override Exception GetBaseException()
    {
        return OriginalException?.GetBaseException() ?? this;
    }
}
