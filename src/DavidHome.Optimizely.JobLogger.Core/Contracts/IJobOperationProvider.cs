using DavidHome.Optimizely.JobLogger.Models;

namespace DavidHome.Optimizely.JobLogger.Contracts;
/// <summary>Starts a telemetry operation in the current async flow. Providers are resolved once per execution scope.</summary>
public interface IJobOperationProvider
{
    IJobOperationScope StartOperation(JobRun run);
}

/// <summary>Completed and disposed in the same async flow that started the operation.</summary>
public interface IJobOperationScope : IDisposable
{
    void Complete(JobRun run, Exception? exception = null);
}
