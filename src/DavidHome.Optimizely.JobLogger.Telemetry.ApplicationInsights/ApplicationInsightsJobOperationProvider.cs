using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.Extensions.Options;

namespace DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights;

public sealed class ApplicationInsightsJobOperationProvider(IOptions<ApplicationInsightsJobOperationOptions> options, TelemetryClient? telemetryClient = null) : IJobOperationProvider
{
    public IJobOperationScope StartOperation(JobRun run)
    {
        if (!options.Value.Enabled)
        {
            return new DisabledScope();
        }

        if (telemetryClient is null)
        {
            throw new InvalidOperationException("Register the application's Application Insights TelemetryClient before enabling job operations.");
        }

        var operation = telemetryClient.StartOperation<RequestTelemetry>($"{options.Value.OperationNamePrefix}{run.DisplayName}");
        operation.Telemetry.Properties["JobExecutionId"] = run.Id.ToString();
        operation.Telemetry.Properties["JobType"] = run.JobType;
        if (run.ScheduledJobId is { } scheduledJobId)
        {
            operation.Telemetry.Properties["ScheduledJobId"] = scheduledJobId.ToString();
        }

        return new Scope(telemetryClient, operation, options.Value.TrackExceptions);
    }

    private sealed class Scope(TelemetryClient client, IOperationHolder<RequestTelemetry> operation, bool trackExceptions) : IJobOperationScope
    {
        private bool _completed;
        private bool _disposed;
        public void Complete(JobRun run, Exception? exception = null)
        {
            if (_completed)
            {
                return;
            }

            _completed = true;
            operation.Telemetry.Success = run.Outcome == JobRunOutcome.Succeeded;
            operation.Telemetry.ResponseCode = run.Outcome switch
            {
                JobRunOutcome.Succeeded => "200",
                JobRunOutcome.Cancelled => "499",
                JobRunOutcome.Interrupted => "503",
                _ => "500"
            };
            operation.Telemetry.Properties["JobOutcome"] = run.Outcome.ToString();
            foreach (var storage in run.StorageResults)
            {
                operation.Telemetry.Properties[$"Storage.{storage.Name}.Succeeded"] = storage.Succeeded.ToString();
            }

            if (trackExceptions && exception is not null && run.Outcome == JobRunOutcome.Failed)
            {
                var error = new ExceptionTelemetry(exception);
                error.Properties["JobExecutionId"] = run.Id.ToString();
                error.Properties["JobType"] = run.JobType;
                client.TrackException(error);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (!_completed)
            {
                operation.Telemetry.Success = false;
                operation.Telemetry.ResponseCode = "503";
                operation.Telemetry.Properties["JobOutcome"] = JobRunOutcome.Interrupted.ToString();
            }

            operation.Dispose();
        }
    }

    private sealed class DisabledScope : IJobOperationScope
    {
        public void Complete(JobRun run, Exception? exception = null)
        {
        }

        public void Dispose()
        {
        }
    }
}
