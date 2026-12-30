using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Contracts;

/// <summary>State and operations shared by the job logger and its participating services.</summary>
public interface IJobLogger : ILogger
{
    /// <summary>Consumer-owned statistics for this execution. Released after summary rendering.</summary>
    object? Statistics
    {
        get; set;
    }

    /// <summary>Gets or sets the execution's summary template, using properties from <see cref="Statistics"/>.</summary>
    string? SummaryTemplate
    {
        get; set;
    }

    /// <summary>Gets the execution identifier, or null before the report starts.</summary>
    Guid? ExecutionId
    {
        get;
    }

    /// <summary>Gets the token signalled by a stop request or host shutdown.</summary>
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
    /// <summary>Gets the current execution snapshot, or null before the report starts.</summary>
    JobRun? Run
    {
        get;
    }

    /// <summary>Starts a report. The supplied job type must match the logger's type argument.</summary>
    /// <param name="jobType">The concrete job type.</param>
    /// <param name="scheduledJobId">Optional scheduler definition identifier.</param>
    /// <param name="displayName">Optional history label.</param>
    /// <returns>The initialized execution snapshot.</returns>
    Task<JobRun> BeginAsync(Type jobType, Guid? scheduledJobId = null, string? displayName = null);

    /// <summary>Starts an execution for the logger's job type and runs its initialization, work, and completion within every registered operation scope.</summary>
    /// <typeparam name="TResult">Result produced by the work.</typeparam>
    /// <param name="jobType">The concrete job type matching the logger.</param>
    /// <param name="action">The work, including report completion.</param>
    /// <param name="scheduledJobId">Optional scheduler definition identifier.</param>
    /// <param name="displayName">Optional history label.</param>
    /// <returns>The result of the work.</returns>
    Task<TResult> RunInOperationAsync<TResult>(Type jobType, Func<CancellationToken, Task<TResult>> action, Guid? scheduledJobId = null, string? displayName = null);

    /// <summary>Runs work and final report completion within every registered operation scope, once per execution.</summary>
    /// <typeparam name="TResult">Result produced by the work.</typeparam>
    /// <param name="action">The work for an execution already started with <see cref="BeginAsync"/>.</param>
    /// <returns>The result of the work.</returns>
    Task<TResult> RunInOperationAsync<TResult>(Func<CancellationToken, Task<TResult>> action);

    /// <summary>Flushes pending logs, releases statistics and finalizes the report.</summary>
    /// <param name="outcome">The final outcome of the work.</param>
    /// <param name="fallbackSummary">Summary to use when a custom summary is unavailable.</param>
    /// <returns>The final execution snapshot.</returns>
    Task<JobRun> CompleteAsync(JobRunOutcome outcome, string? fallbackSummary = null);

    /// <summary>Requests cooperative cancellation of this execution.</summary>
    void RequestCancellation();

    /// <summary>Builds a viewer link for this execution.</summary>
    /// <param name="storageName">Optional storage provider to select.</param>
    /// <returns>The URL supplied by the host.</returns>
    string GetViewerUrl(string? storageName = null);
}

/// <summary>Provides host-specific links to execution reports.</summary>
public interface IJobLogUrlProvider
{
    /// <summary>Builds a viewer link for a stored execution.</summary>
    /// <param name="runId">The execution identifier.</param>
    /// <param name="storageName">Storage provider to select.</param>
    /// <returns>The viewer URL.</returns>
    string GetViewerUrl(Guid runId, string storageName);
}
