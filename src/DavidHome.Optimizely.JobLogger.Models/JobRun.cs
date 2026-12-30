using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Models;

/// <summary>State of the work performed by a job, independent of persistence failures.</summary>
public enum JobRunOutcome
{
    /// <summary>The job is still executing.</summary>
    Running,
    /// <summary>The work finished successfully.</summary>
    Succeeded,
    /// <summary>The job stopped in response to cancellation.</summary>
    Cancelled,
    /// <summary>The job reported an error or threw an exception.</summary>
    Failed,
    /// <summary>The execution ended without a normal completion report.</summary>
    Interrupted
}

/// <summary>Result of persisting a run to a single storage provider.</summary>
/// <param name="Name">Registered provider name.</param>
/// <param name="EntriesWritten">Number of entries confirmed by this provider.</param>
/// <param name="Succeeded">Whether the provider has persisted the report without errors.</param>
/// <param name="Error">Provider error, if any.</param>
public sealed record JobStorageResult(string Name, long EntriesWritten, bool Succeeded, string? Error = null)
{
}

/// <summary>Snapshot of one execution, including its metadata and storage results.</summary>
public sealed record JobRun
{
    /// <summary>Gets the identifier unique to this execution.</summary>
    public required Guid Id
    {
        get; init;
    }
    /// <summary>Gets the scheduler's job definition identifier, when available.</summary>
    public Guid? ScheduledJobId
    {
        get; init;
    }
    /// <summary>Gets the name of the concrete job type.</summary>
    public required string JobType
    {
        get; init;
    }
    /// <summary>Gets the name displayed in execution history.</summary>
    public required string DisplayName
    {
        get; init;
    }
    /// <summary>Gets the UTC start time.</summary>
    public required DateTimeOffset StartedAt
    {
        get; init;
    }
    /// <summary>Gets the UTC time of the most recent update or heartbeat.</summary>
    public required DateTimeOffset LastUpdatedAt
    {
        get; init;
    }
    /// <summary>Gets the UTC completion time, if known.</summary>
    public DateTimeOffset? CompletedAt
    {
        get; init;
    }
    /// <summary>Gets the state of this execution.</summary>
    public JobRunOutcome Outcome { get; init; } = JobRunOutcome.Running;
    /// <summary>Gets the rendered summary, if available.</summary>
    public string? Summary
    {
        get; init;
    }
    /// <summary>Gets the latest result for each configured storage provider.</summary>
    public IReadOnlyList<JobStorageResult> StorageResults { get; init; } = [];
}

/// <summary>A single structured log entry, ordered within an execution.</summary>
public sealed record JobLogEntry
{
    /// <summary>Gets the one-based entry number within this execution.</summary>
    public required long Sequence
    {
        get; init;
    }
    /// <summary>Gets the original local timestamp and offset of the job host.</summary>
    public required DateTimeOffset Timestamp
    {
        get; init;
    }
    /// <summary>Gets the severity of this entry.</summary>
    public required LogLevel Level
    {
        get; init;
    }
    /// <summary>Gets the logger category.</summary>
    public required string Category
    {
        get; init;
    }
    /// <summary>Gets the event identifier.</summary>
    public int EventId
    {
        get; init;
    }
    /// <summary>Gets the optional event name.</summary>
    public string? EventName
    {
        get; init;
    }
    /// <summary>Gets the formatted log message.</summary>
    public required string Message
    {
        get; init;
    }
    /// <summary>Gets the captured exception text, if present.</summary>
    public string? Exception
    {
        get; init;
    }
    /// <summary>Gets the logging scopes active when the entry was recorded.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];
}

/// <summary>A stored entry or a change in the execution's state.</summary>
/// <param name="Position">The provider's durable cursor for resuming a stream.</param>
/// <param name="Entry">The log entry, for an entry event.</param>
/// <param name="Run">The execution snapshot, for a status event.</param>
public sealed record JobLogStreamEvent(long Position, JobLogEntry? Entry = null, JobRun? Run = null)
{
}

/// <summary>One page of execution history.</summary>
/// <param name="Items">Executions in this page.</param>
/// <param name="ContinuationToken">Opaque token for the next page, or null at the end.</param>
public sealed record JobRunPage(IReadOnlyList<JobRun> Items, string? ContinuationToken = null)
{
}

/// <summary>JSON conventions shared by storage providers and clients.</summary>
public static class JobLogJson
{
    /// <summary>Gets the web defaults with string enums and HTML escaping.</summary>
    public static JsonSerializerOptions Options
    {
        get;
    } = new(JsonSerializerDefaults.Web)
    {
        Converters =
        {
            new JsonStringEnumConverter()
        }
    };
}
