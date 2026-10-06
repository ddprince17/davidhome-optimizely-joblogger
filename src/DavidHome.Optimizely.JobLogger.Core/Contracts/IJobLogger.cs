using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Contracts;

public interface IJobLogger : ILogger
{
    /// <summary>Consumer-owned statistics for this execution. Released after summary rendering.</summary>
    object? Statistics { get; set; }
    string? SummaryTemplate { get; set; }
    Guid? ExecutionId { get; }
    CancellationToken CancellationToken { get; }
    IJobExecution Execution { get; }
}

public interface IJobLogger<out TJob> : IJobLogger, ILogger<TJob>;

/// <summary>Also supports non-CMS background work; resolve it and its services inside a fresh DI scope.</summary>
public interface IJobExecution
{
    JobRun? Run { get; }
    Task<JobRun> BeginAsync(Type jobType, Guid? scheduledJobId = null, string? displayName = null);
    Task<JobRun> CompleteAsync(JobRunOutcome outcome, string? fallbackSummary = null);
    void RequestCancellation();
    string GetViewerUrl(string? storageName = null);
}

public interface IJobLogUrlProvider
{
    string GetViewerUrl(Guid runId, string storageName);
}
