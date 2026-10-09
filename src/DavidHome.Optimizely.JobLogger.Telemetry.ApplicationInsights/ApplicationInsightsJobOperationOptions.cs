namespace DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights;

public sealed class ApplicationInsightsJobOperationOptions
{
    public const string SectionName = "DavidHome:JobLogger:ApplicationInsights";
    public bool Enabled { get; set; } = true;
    public string OperationNamePrefix { get; set; } = "Scheduled job: ";
    /// <summary>Track the unhandled exception explicitly. Disable when the application's logger already tracks it.</summary>
    public bool TrackExceptions { get; set; } = true;
}
