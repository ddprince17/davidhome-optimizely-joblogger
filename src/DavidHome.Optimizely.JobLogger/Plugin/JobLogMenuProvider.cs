using System.Security.Claims;
using DavidHome.Optimizely.JobLogger.Controllers;
using EPiServer.Security;
using EPiServer.Shell;
using EPiServer.Shell.Navigation;
using Microsoft.AspNetCore.Http;

namespace DavidHome.Optimizely.JobLogger.Plugin;

[MenuProvider]
public sealed class JobLogMenuProvider(PermissionService permissions, IHttpContextAccessor httpContext) : IMenuProvider
{
    public IEnumerable<MenuItem> GetMenuItems()
    {
        yield return new UrlMenuItem("Job logs", "/global/cms/dhjoblogger", Paths.ToResource(typeof(JobLogsController), "JobLogs/Index"))
        {
            SortIndex = 100,
            IsAvailable = _ => permissions.IsPermitted(httpContext.HttpContext?.User ?? new ClaimsPrincipal(), JobLogPermissions.ViewLogs)
        };
    }
}
