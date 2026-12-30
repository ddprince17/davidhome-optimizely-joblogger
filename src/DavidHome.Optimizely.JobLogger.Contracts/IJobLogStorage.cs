using DavidHome.Optimizely.JobLogger.Models;

namespace DavidHome.Optimizely.JobLogger.Contracts;

/// <summary>Implementations must support one writer and concurrent readers on different application instances.</summary>
public interface IJobLogStorage
{
    /// <summary>Gets the unique name used by the viewer and summaries to identify this provider.</summary>
    string Name
    {
        get;
    }

    /// <summary>Initializes storage for a new execution.</summary>
    /// <param name="run">Initial snapshot.</param>
    /// <param name="cancellationToken">Cancels initialization.</param>
    /// <returns>The writer dedicated to this execution.</returns>
    Task<IJobLogWriter> CreateWriterAsync(JobRun run, CancellationToken cancellationToken = default);

    /// <summary>Retrieves the most recent snapshot of a run.</summary>
    /// <param name="runId">Execution identifier.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The snapshot, or null when the run is unavailable.</returns>
    Task<JobRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>Lists executions from newest to oldest.</summary>
    /// <param name="pageSize">Maximum number of executions to retrieve.</param>
    /// <param name="continuationToken">Token returned by a previous page.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>A page of execution snapshots.</returns>
    Task<JobRunPage> ListRunsAsync(int pageSize = 50, string? continuationToken = null, CancellationToken cancellationToken = default);

    /// <summary>Replays stored events and optionally follows a running job.</summary>
    /// <param name="runId">Execution identifier.</param>
    /// <param name="position">Last acknowledged position, or zero to start at the beginning.</param>
    /// <param name="follow">Whether to wait for new entries until completion.</param>
    /// <param name="cancellationToken">Cancels the stream.</param>
    /// <returns>Ordered entries and execution updates.</returns>
    IAsyncEnumerable<JobLogStreamEvent> ReadAsync(Guid runId, long position = 0, bool follow = true, CancellationToken cancellationToken = default);
}

/// <summary>A writer belongs to one execution. A successful WriteAsync must durably commit the entire ordered batch.</summary>
public interface IJobLogWriter : IAsyncDisposable
{
    /// <summary>Commits an ordered batch to durable storage.</summary>
    /// <param name="entries">Entries in execution order.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the batch has been saved.</returns>
    Task WriteAsync(IReadOnlyList<JobLogEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>Records a heartbeat or the final outcome and summary.</summary>
    /// <param name="run">Latest execution snapshot.</param>
    /// <param name="cancellationToken">Cancels the update.</param>
    /// <returns>A task that completes when the snapshot has been saved.</returns>
    Task UpdateRunAsync(JobRun run, CancellationToken cancellationToken = default);
}
