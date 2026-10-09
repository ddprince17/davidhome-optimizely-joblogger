using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Controllers;
using EPiServer.Shell;

namespace DavidHome.Optimizely.JobLogger.Services;

public sealed class CmsJobLogUrlProvider : IJobLogUrlProvider
{
    public string GetViewerUrl(Guid runId, string storageName)
    {
        return Paths.ToResource(typeof(JobLogsController), $"JobLogs/Index/{runId:D}?storage={Uri.EscapeDataString(storageName)}");
    }
}
