using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger;

public sealed class JobLoggerOptions
{
    public const string SectionName = "DavidHome:JobLogger";
    public LogLevel MinimumLevel { get; set; } = LogLevel.Information;
    public int QueueCapacity { get; set; } = 10_000;
    public int BatchSize { get; set; } = 128;
    public int MaxEntryCharacters { get; set; } = 32_768;
    public TimeSpan FlushInterval { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan HeartbeatInterval { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan StorageOperationTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
