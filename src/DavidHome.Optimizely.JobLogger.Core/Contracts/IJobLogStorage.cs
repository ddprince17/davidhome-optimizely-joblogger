using DavidHome.Optimizely.JobLogger.Models;

namespace DavidHome.Optimizely.JobLogger.Contracts;
/// <summary>Implementations must support one writer and concurrent readers on different application instances.</summary>
public interface IJobLogStorage
{
    string Name
    {
        get;
    }

    Task<IJobLogWriter> CreateWriterAsync(JobRun run, CancellationToken cancellationToken = default);
    Task<JobRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default);
    Task<JobRunPage> ListRunsAsync(int pageSize = 50, string? continuationToken = null, CancellationToken cancellationToken = default);
    IAsyncEnumerable<JobLogStreamEvent> ReadAsync(Guid runId, long position = 0, bool follow = true, CancellationToken cancellationToken = default);
}

/// <summary>A writer belongs to one execution. A successful WriteAsync must durably commit the entire ordered batch.</summary>
public interface IJobLogWriter : IAsyncDisposable
{
    Task WriteAsync(IReadOnlyList<JobLogEntry> entries, CancellationToken cancellationToken = default);
    // Used for periodic heartbeats and for the final outcome and summary, after logs have drained.
    Task UpdateRunAsync(JobRun run, CancellationToken cancellationToken = default);
}
