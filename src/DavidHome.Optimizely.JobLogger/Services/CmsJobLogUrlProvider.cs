using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Controllers;
using EPiServer.Shell;

namespace DavidHome.Optimizely.JobLogger.Services;

public sealed class CmsJobLogUrlProvider : IJobLogUrlProvider
{
    public string GetViewerUrl(Guid runId, string storageName)
    {
        return ViewerPath(runId, storageName);
    }

    // Both CMS shells match the menu item by exact path. A trailing execution ID leaves the sidebar loading.
    internal static string ViewerPath(Guid? runId = null, string? storage = null)
    {
        var path = Paths.ToResource(typeof(JobLogsController), "JobLogs/Index");
        if (!runId.HasValue)
        {
            return path;
        }

        var url = $"{path}?id={runId:D}";
        // The status script accepts only unreserved characters and percent-encoded bytes in provider names.
        return storage is null ? url : $"{url}&storage={Uri.EscapeDataString(storage)}";
    }
}
