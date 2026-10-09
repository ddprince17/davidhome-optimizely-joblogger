using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Models;

public enum JobRunOutcome
{
    Running,
    Succeeded,
    Cancelled,
    Failed,
    Interrupted
}

public sealed record JobStorageResult(string Name, long EntriesWritten, bool Succeeded, string? Error = null)
{
}

public sealed record JobRun
{
    public required Guid Id
    {
        get; init;
    }
    public Guid? ScheduledJobId
    {
        get; init;
    }
    public required string JobType
    {
        get; init;
    }
    public required string DisplayName
    {
        get; init;
    }
    public required DateTimeOffset StartedAt
    {
        get; init;
    }
    public required DateTimeOffset LastUpdatedAt
    {
        get; init;
    }
    public DateTimeOffset? CompletedAt
    {
        get; init;
    }
    public JobRunOutcome Outcome { get; init; } = JobRunOutcome.Running;
    public string? Summary
    {
        get; init;
    }
    public IReadOnlyList<JobStorageResult> StorageResults { get; init; } = [];
}

public sealed record JobLogEntry
{
    public required long Sequence
    {
        get; init;
    }
    public required DateTimeOffset Timestamp
    {
        get; init;
    }
    public required LogLevel Level
    {
        get; init;
    }
    public required string Category
    {
        get; init;
    }
    public int EventId
    {
        get; init;
    }
    public string? EventName
    {
        get; init;
    }
    public required string Message
    {
        get; init;
    }
    public string? Exception
    {
        get; init;
    }
    public IReadOnlyList<string> Scopes { get; init; } = [];
}

/// <summary>Position is the provider's durable cursor, suitable for reconnecting a live viewer.</summary>
public sealed record JobLogStreamEvent(long Position, JobLogEntry? Entry = null, JobRun? Run = null)
{
}

public sealed record JobRunPage(IReadOnlyList<JobRun> Items, string? ContinuationToken = null)
{
}

public static class JobLogJson
{
    // Web defaults escape HTML characters, including those inside the Razor bootstrap script.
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
