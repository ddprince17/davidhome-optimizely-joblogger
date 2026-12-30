using System.Text.Json;
using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.Extensions.Logging;
#if CONTRACTS
using DavidHome.Optimizely.JobLogger.Contracts;
#endif

var entry = new JobLogEntry
{
    Sequence = 1,
    Timestamp = DateTimeOffset.Now,
    Category = "Import",
    Level = LogLevel.Warning,
    Message = "Skipped a record"
};
var json = JsonSerializer.Serialize(entry, JobLogJson.Options);
var restored = JsonSerializer.Deserialize<JobLogEntry>(json, JobLogJson.Options);
if (restored?.Level != entry.Level || restored.Message != entry.Message ||
    typeof(JobRun).Assembly.GetName().Name != "DavidHome.Optimizely.JobLogger.Models")
{
    throw new InvalidOperationException("The standalone Models package did not preserve the log entry.");
}

#if CONTRACTS
if (typeof(IJobLogger<>).Assembly.GetName().Name != "DavidHome.Optimizely.JobLogger.Contracts" ||
    !typeof(IJobLogger<Program>).IsAssignableTo(typeof(ILogger<Program>)) ||
    typeof(IJobExecution).GetProperty(nameof(IJobExecution.Run))?.PropertyType != typeof(JobRun))
{
    throw new InvalidOperationException("The standalone Contracts package did not load the shared logger and model types.");
}
#endif
