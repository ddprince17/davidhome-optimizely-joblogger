using DavidHome.Optimizely.JobLogger;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Controllers;
using DavidHome.Optimizely.JobLogger.Services;
using EPiServer.Shell.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

public static class JobLoggerCmsServiceCollectionExtensions
{
    public static JobLoggerBuilder AddDavidHomeJobLogger(this IServiceCollection services, Action<JobLoggerOptions>? configure = null)
    {
        return AddCmsIntegration(services.AddJobLoggerCore(configure));
    }

    public static JobLoggerBuilder AddDavidHomeJobLogger(this IServiceCollection services, IConfiguration configuration, Action<JobLoggerOptions>? configure = null)
    {
        return AddCmsIntegration(services.AddJobLoggerCore(configuration, configure));
    }

    private static JobLoggerBuilder AddCmsIntegration(JobLoggerBuilder builder)
    {
        var services = builder.Services;
        services.AddHttpContextAccessor();
        services.TryAddSingleton<IJobLogUrlProvider, CmsJobLogUrlProvider>();
        services.Configure<ProtectedModuleOptions>(options =>
        {
            if (!options.Items.Any(item => item.Name.Equals(JobLogConstants.ModuleName, StringComparison.OrdinalIgnoreCase)))
            {
                options.Items.Add(new ModuleDetails { Name = JobLogConstants.ModuleName });
            }
        });
        services.AddControllersWithViews().AddApplicationPart(typeof(JobLogsController).Assembly);
        return builder;
    }
}
