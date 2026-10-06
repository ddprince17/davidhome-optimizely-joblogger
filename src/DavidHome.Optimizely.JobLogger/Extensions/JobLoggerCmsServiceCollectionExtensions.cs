using DavidHome.Optimizely.JobLogger;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Controllers;
using DavidHome.Optimizely.JobLogger.Services;
using EPiServer.Shell.Modules;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

public static class JobLoggerCmsServiceCollectionExtensions
{
    public static JobLoggerBuilder AddDavidHomeJobLogger(this IServiceCollection services, Action<JobLoggerOptions>? configure = null)
    {
        var builder = services.AddJobLoggerCore(configure);
        services.AddHttpContextAccessor();
        services.TryAddSingleton<IJobLogUrlProvider, CmsJobLogUrlProvider>();
        services.Configure<ProtectedModuleOptions>(options =>
        {
            if (!options.Items.Any(item => item.Name.Equals(JobLogConstants.ModuleName, StringComparison.OrdinalIgnoreCase)))
                options.Items.Add(new ModuleDetails { Name = JobLogConstants.ModuleName });
        });
        services.AddControllersWithViews().AddApplicationPart(typeof(JobLogsController).Assembly);
        return builder;
    }
}
