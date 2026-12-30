using DavidHome.Optimizely.JobLogger.Contracts;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Services;

public sealed class JobLogger<TJob>(ILogger<TJob> logger, JobExecutionContext<TJob> context) : IJobLogger<TJob>
{
    public object? Statistics
    {
        get
        {
            return context.Statistics;
        }

        set
        {
            context.Statistics = value;
        }
    }

    public string? SummaryTemplate
    {
        get
        {
            return context.SummaryTemplate;
        }

        set
        {
            context.SummaryTemplate = value;
        }
    }

    public Guid? ExecutionId
    {
        get
        {
            return context.Run?.Id;
        }
    }

    public CancellationToken CancellationToken
    {
        get
        {
            return context.CancellationToken;
        }
    }

    public IJobExecution Execution
    {
        get
        {
            return context;
        }
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        return logger.IsEnabled(logLevel) || context.IsEnabled(logLevel);
    }

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        var forwarded = logger.BeginScope(state);
        try
        {
            return new CombinedScope(context.Scopes.Push(state), forwarded);
        }
        catch
        {
            forwarded?.Dispose();
            throw;
        }
    }

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        // Keep the original state, event ID, formatter, exception, and scopes for Microsoft providers.
        // Capture first so a throwing external logging provider cannot discard the execution report.
        if (context.IsEnabled(logLevel))
        {
            context.Write(logLevel, typeof(TJob).FullName ?? typeof(TJob).Name, eventId, formatter(state, exception), exception);
        }

        logger.Log(logLevel, eventId, state, exception, formatter);
    }

    private sealed class CombinedScope(IDisposable captured, IDisposable? forwarded) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                captured.Dispose();
            }
            finally
            {
                forwarded?.Dispose();
            }
        }
    }
}
