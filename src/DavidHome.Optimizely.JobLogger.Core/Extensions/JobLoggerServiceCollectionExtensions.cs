using DavidHome.Optimizely.JobLogger;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Services;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Microsoft.Extensions.DependencyInjection;

public sealed class JobLoggerBuilder(IServiceCollection services)
{
    public IServiceCollection Services { get; } = services;

    public JobLoggerBuilder AddStorage<TStorage>() where TStorage : class, IJobLogStorage
    {
        Services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobLogStorage, TStorage>());
        return this;
    }
}

public static class JobLoggerServiceCollectionExtensions
{
    public static JobLoggerBuilder AddJobLoggerCore(this IServiceCollection services, Action<JobLoggerOptions>? configure = null)
    {
        services.AddLogging();
        var options = services.AddOptions<JobLoggerOptions>()
            .Validate(o => o.QueueCapacity > 0 && o.BatchSize > 0 && o.BatchSize <= o.QueueCapacity, "Invalid logging queue or batch size.")
            .Validate(o => o.MaxEntryCharacters is > 0 and <= 65_536, "MaxEntryCharacters must be between 1 and 65536.")
            .Validate(o => o.FlushInterval > TimeSpan.Zero && o.HeartbeatInterval > TimeSpan.Zero && o.StorageOperationTimeout > TimeSpan.Zero,
                "Logging intervals and timeouts must be positive.")
            .ValidateOnStart();
        if (configure is not null) options.Configure(configure);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<JobExecutionContext>();
        services.TryAddScoped<IJobExecution>(sp => sp.GetRequiredService<JobExecutionContext>());
        services.TryAddScoped(typeof(IJobLogger<>), typeof(JobLogger<>));
        // ILogger<T> remains the application's normal logger, preventing circular resolution.
        return new JobLoggerBuilder(services);
    }
}
