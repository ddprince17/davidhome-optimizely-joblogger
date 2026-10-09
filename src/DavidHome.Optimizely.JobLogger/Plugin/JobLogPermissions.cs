using EPiServer.DataAnnotations;
using EPiServer.Security;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace DavidHome.Optimizely.JobLogger.Plugin;

[PermissionTypes]
public static class JobLogPermissions
{
    public const string GroupName = "JobLogger";
    public const string ViewName = "ViewLogs";
    public static PermissionType ViewLogs { get; } = new(GroupName, ViewName);
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ViewJobLogsAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        if (context.HttpContext.User.Identity?.IsAuthenticated != true)
        {
            context.Result = new ChallengeResult();
        }
        else if (!context.HttpContext.RequestServices.GetRequiredService<PermissionService>().IsPermitted(context.HttpContext.User, JobLogPermissions.ViewLogs))
        {
            context.Result = new ForbidResult();
        }
    }
}
