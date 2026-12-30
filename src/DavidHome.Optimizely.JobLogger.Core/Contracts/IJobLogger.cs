using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Contracts;

public interface IJobLogger : ILogger
{
    /// <summary>Consumer-owned statistics for this execution. Released after summary rendering.</summary>
    object? Statistics
    {
        get; set;
    }

    string? SummaryTemplate
    {
        get; set;
    }

    Guid? ExecutionId
    {
        get;
    }

    CancellationToken CancellationToken
    {
        get;
    }

    /// <summary>Gets the lifecycle for this logger's job type and DI scope.</summary>
    IJobExecution Execution
    {
        get;
    }
}

/// <summary>Shares one execution with services using the same job type in the same DI scope.</summary>
/// <typeparam name="TJob">The concrete scheduled job or background task type.</typeparam>
public interface IJobLogger<TJob> : IJobLogger, ILogger<TJob>
{
}

/// <summary>Access the execution through <see cref="IJobLogger.Execution"/> on a scoped <see cref="IJobLogger{TJob}"/>.</summary>
public interface IJobExecution
{
    JobRun? Run
    {
        get;
    }

    /// <summary>Starts a report. The supplied job type must match the logger's type argument.</summary>
    Task<JobRun> BeginAsync(Type jobType, Guid? scheduledJobId = null, string? displayName = null);
    /// <summary>Starts an execution for the logger's job type and runs its initialization, work, and completion within every registered operation scope.</summary>
    Task<TResult> RunInOperationAsync<TResult>(Type jobType, Func<CancellationToken, Task<TResult>> action, Guid? scheduledJobId = null, string? displayName = null);
    /// <summary>Runs work and final report completion within every registered operation scope, once per execution.</summary>
    Task<TResult> RunInOperationAsync<TResult>(Func<CancellationToken, Task<TResult>> action);
    Task<JobRun> CompleteAsync(JobRunOutcome outcome, string? fallbackSummary = null);
    void RequestCancellation();
    string GetViewerUrl(string? storageName = null);
}

public interface IJobLogUrlProvider
{
    string GetViewerUrl(Guid runId, string storageName);
}
