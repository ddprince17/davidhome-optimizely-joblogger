using DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights;

namespace Microsoft.Extensions.DependencyInjection;

public static class ApplicationInsightsJobLoggerBuilderExtensions
{
    public static JobLoggerBuilder AddApplicationInsightsOperations(this JobLoggerBuilder builder, Action<ApplicationInsightsJobOperationOptions>? configure = null)
    {
        builder.AddOptions(ApplicationInsightsJobOperationOptions.SectionName, configure).Validate(options => options.OperationNamePrefix is not null, "OperationNamePrefix cannot be null.").ValidateOnStart();
        return builder.AddOperationProvider<ApplicationInsightsJobOperationProvider>();
    }
}
