using DavidHome.Optimizely.JobLogger;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

public sealed class JobLoggerBuilder(IServiceCollection services, IConfiguration? configuration = null)
{
    public IServiceCollection Services { get; } = services;
    public IConfiguration? Configuration { get; } = configuration;

    /// <summary>Bind an optional section from the supplied configuration or the application's DI configuration.</summary>
    public OptionsBuilder<TOptions> AddOptions<TOptions>(string sectionName, Action<TOptions>? configure = null, string name = "")
        where TOptions : class
    {
        var options = Services.AddOptions<TOptions>(name).Configure<IServiceProvider>((value, serviceProvider) =>
        {
            var source = Configuration ?? serviceProvider.GetService<IConfiguration>();
            source?.GetSection(sectionName).Bind(value);
        });
        if (configure is not null)
        {
            options.Configure(configure);
        }

        return options;
    }

    public JobLoggerBuilder AddStorage<TStorage>()
        where TStorage : class, IJobLogStorage
    {
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobLogStorage, TStorage>());
        return this;
    }

    public JobLoggerBuilder AddOperationProvider<TProvider>()
        where TProvider : class, IJobOperationProvider
    {
        Services.TryAddEnumerable(ServiceDescriptor.Scoped<IJobOperationProvider, TProvider>());
        return this;
    }
}

public static class JobLoggerServiceCollectionExtensions
{
    public static JobLoggerBuilder AddJobLoggerCore(this IServiceCollection services, Action<JobLoggerOptions>? configure = null)
    {
        return RegisterCore(services, null, configure);
    }

    public static JobLoggerBuilder AddJobLoggerCore(this IServiceCollection services, IConfiguration configuration, Action<JobLoggerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return RegisterCore(services, configuration, configure);
    }

    private static JobLoggerBuilder RegisterCore(IServiceCollection services, IConfiguration? configuration, Action<JobLoggerOptions>? configure)
    {
        var builder = new JobLoggerBuilder(services, configuration);
        services.AddLogging();
        builder.AddOptions(JobLoggerOptions.SectionName, configure).Validate(o => o.QueueCapacity > 0 && o.BatchSize > 0 && o.BatchSize <= o.QueueCapacity, "Invalid logging queue or batch size.").Validate(o => o.MaxEntryCharacters is > 0 and <= 65_536, "MaxEntryCharacters must be between 1 and 65536.").Validate(o => o.FlushInterval > TimeSpan.Zero && o.HeartbeatInterval > TimeSpan.Zero && o.StorageOperationTimeout > TimeSpan.Zero, "Logging intervals and timeouts must be positive.").ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<JobExecutionContext>();
        services.TryAddScoped<IJobExecution>(sp => sp.GetRequiredService<JobExecutionContext>());
        services.TryAddScoped(typeof(IJobLogger<>), typeof(JobLogger<>));
        // ILogger<T> remains the application's normal logger, preventing circular resolution.
        return builder;
    }
}
