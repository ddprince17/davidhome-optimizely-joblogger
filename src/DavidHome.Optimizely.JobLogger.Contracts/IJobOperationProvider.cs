using DavidHome.Optimizely.JobLogger.Models;

namespace DavidHome.Optimizely.JobLogger.Contracts;

/// <summary>Starts a telemetry operation in the current async flow. Providers are resolved once per execution scope.</summary>
public interface IJobOperationProvider
{
    /// <summary>Starts telemetry for an execution.</summary>
    /// <param name="run">Initial execution snapshot.</param>
    /// <returns>The scope for this execution.</returns>
    IJobOperationScope StartOperation(JobRun run);
}

/// <summary>Completed and disposed in the same async flow that started the operation.</summary>
public interface IJobOperationScope : IDisposable
{
    /// <summary>Reports the final outcome before the operation scope is disposed.</summary>
    /// <param name="run">Final execution snapshot.</param>
    /// <param name="exception">Original exception if the work failed.</param>
    void Complete(JobRun run, Exception? exception = null);
}
