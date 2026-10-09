using EPiServer.Shell;
using Microsoft.AspNetCore.Mvc.Routing;

namespace DavidHome.Optimizely.JobLogger.Controllers;

[AttributeUsage(AttributeTargets.Class)]
public sealed class ModuleRouteAttribute(Type moduleType) : Attribute, IRouteTemplateProvider
{
    public string Template
    {
        get
        {
            return Paths.ToResource(moduleType, "{controller}/{action}/{id?}");
        }
    }

    public int? Order
    {
        get
        {
            return 0;
        }
    }

    public string? Name
    {
        get
        {
            return JobLogConstants.ModuleName;
        }
    }
}
