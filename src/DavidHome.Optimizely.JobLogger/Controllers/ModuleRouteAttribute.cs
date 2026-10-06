using EPiServer.Shell;
using Microsoft.AspNetCore.Mvc.Routing;

namespace DavidHome.Optimizely.JobLogger.Controllers;

[AttributeUsage(AttributeTargets.Class)]
public sealed class ModuleRouteAttribute(Type moduleType) : Attribute, IRouteTemplateProvider
{
    public string Template => Paths.ToResource(moduleType, "{controller}/{action}/{id?}");
    public int? Order => 0;
    public string? Name => JobLogConstants.ModuleName;
}
