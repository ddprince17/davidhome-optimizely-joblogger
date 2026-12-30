using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using DavidHome.Optimizely.JobLogger.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: Parallelize(Workers = 4, Scope = ExecutionScope.MethodLevel)]
namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
public sealed class JobLoggerTests
{
    [TestMethod]
    public void FormerCoreTypeNamesResolveToThePublicContractsAndModels()
    {
        var core = typeof(JobLoggerOptions).Assembly;
        var contracts = typeof(IJobLogger<>).Assembly;
        var models = typeof(JobRun).Assembly;
        Assert.AreEqual("DavidHome.Optimizely.JobLogger.Contracts", contracts.GetName().Name);
        Assert.AreEqual("DavidHome.Optimizely.JobLogger.Models", models.GetName().Name);
        Type[] formerCoreTypes =
        [
            typeof(IJobLogger), typeof(IJobLogger<>), typeof(IJobExecution), typeof(IJobLogUrlProvider),
            typeof(IJobLogStorage), typeof(IJobLogWriter), typeof(IJobOperationProvider), typeof(IJobOperationScope),
            typeof(JobRunOutcome), typeof(JobStorageResult), typeof(JobRun), typeof(JobLogEntry),
            typeof(JobLogStreamEvent), typeof(JobRunPage), typeof(JobLogJson)
        ];
        foreach (var type in formerCoreTypes)
        {
            Assert.AreNotSame(core, type.Assembly);
            Assert.AreSame(type, core.GetType(type.FullName!, throwOnError: true));
        }
    }

    internal static ServiceProvider CreateServices(params IJobLogStorage[] storages)
    {
        var services = new ServiceCollection();
        services.AddJobLoggerCore(options =>
        {
            options.FlushInterval = TimeSpan.FromMilliseconds(5);
            options.HeartbeatInterval = TimeSpan.FromMilliseconds(20);
            options.QueueCapacity = 16;
            options.BatchSize = 8;
            options.MinimumLevel = LogLevel.Trace;
        });
        foreach (var storage in storages)
        {
            services.AddSingleton(storage);
        }

        services.AddSingleton<IJobLogUrlProvider, TestUrlProvider>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    [TestMethod]
    public async Task ExecutionIdsEncodeTheirStartTimeAndRetainRandomnessWithinAMillisecond()
    {
        var services = new ServiceCollection();
        var timestamp = DateTimeOffset.FromUnixTimeMilliseconds(0x0123456789ab);
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(timestamp));
        services.AddSingleton<IJobLogStorage>(new TestStorage());
        services.AddJobLoggerCore();
        await using var provider = services.BuildServiceProvider();
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var a = await first.ServiceProvider.GetRequiredService<IJobLogger<JobA>>().Execution.BeginAsync(typeof(JobA));
        var b = await second.ServiceProvider.GetRequiredService<IJobLogger<JobA>>().Execution.BeginAsync(typeof(JobA));
        Assert.AreNotEqual(a.Id, b.Id);
        foreach (var run in new[] { a, b })
        {
            Assert.AreEqual(timestamp, run.StartedAt);
            StringAssert.Matches(run.Id.ToString("D"), new("^01234567-89ab-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$"));
        }
    }

    [TestMethod]
    public async Task EveryEntryPreservesTheWritersLocalOffsetWhileRunMetadataStaysInUtc()
    {
        var now = new DateTimeOffset(2026, 12, 30, 22, 45, 0, TimeSpan.Zero);
        var zone = TimeZoneInfo.CreateCustomTimeZone("Job host", TimeSpan.FromHours(5.5), "Local", "Local");
        var storage = new TestStorage();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(now, zone));
        services.AddSingleton<IJobLogStorage>(storage);
        services.AddJobLoggerCore(options => options.FlushInterval = TimeSpan.FromMilliseconds(5));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();

        await logger.Execution.BeginAsync(typeof(JobA));
        logger.LogWarning("Delayed");
        logger.LogError("Rejected");
        var run = await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded);

        Assert.AreEqual(TimeSpan.Zero, run.StartedAt.Offset);
        var entries = storage.Entries[run.Id];
        CollectionAssert.AreEqual(new[] { LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Information },
            entries.Select(entry => entry.Level).ToArray());
        foreach (var entry in entries)
        {
            Assert.IsTrue(now.ToOffset(zone.BaseUtcOffset).EqualsExact(entry.Timestamp));
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now, TimeZoneInfo? zone = null) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone
        {
            get
            {
                return zone ?? TimeZoneInfo.Utc;
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }

    [TestMethod]
    public async Task ScopesSeparateConcurrentRunsOfTheSameJob()
    {
        var storage = new TestStorage();
        await using var services = CreateServices(storage);
        await using var first = services.CreateAsyncScope();
        await using var second = services.CreateAsyncScope();
        var a = first.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        var b = second.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        await Task.WhenAll(a.Execution.BeginAsync(typeof(JobA)), b.Execution.BeginAsync(typeof(JobA)));
        a.Statistics = new
        {
            Count = 10
        };
        b.Statistics = new
        {
            Count = 20
        };
        a.SummaryTemplate = b.SummaryTemplate = "Processed {{Count}}";
        a.LogInformation("first execution");
        b.LogInformation("second execution");
        var reports = await Task.WhenAll(a.Execution.CompleteAsync(JobRunOutcome.Succeeded), b.Execution.CompleteAsync(JobRunOutcome.Succeeded));
        Assert.AreNotEqual(reports[0].Id, reports[1].Id);
        Assert.IsTrue(reports[0].Summary!.Contains("Processed 10", StringComparison.Ordinal));
        Assert.IsTrue(reports[1].Summary!.Contains("Processed 20", StringComparison.Ordinal));
        Assert.IsFalse(storage.Entries[reports[0].Id].Any(e => e.Message == "second execution"));
        Assert.IsFalse(storage.Entries[reports[1].Id].Any(e => e.Message == "first execution"));
        Assert.IsNull(a.Statistics);
        Assert.IsNull(b.Statistics);
    }

    [TestMethod]
    public async Task AnIdleJobLoggerCannotWriteIntoAnotherJobsReport()
    {
        var storage = new TestStorage();
        await using var services = CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var active = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        var idle = scope.ServiceProvider.GetRequiredService<IJobLogger<JobB>>();

        await active.Execution.BeginAsync(typeof(JobA));
        using (idle.BeginScope("Idle scope"))
        {
            idle.LogWarning("Unrelated warning");
            active.LogInformation("Active job");
        }

        var report = await active.Execution.CompleteAsync(JobRunOutcome.Succeeded);
        var entries = storage.Entries[report.Id];
        Assert.IsFalse(entries.Any(entry => entry.Message == "Unrelated warning"));
        Assert.AreEqual(0, entries.Single(entry => entry.Message == "Active job").Scopes.Count);
        Assert.IsNull(idle.ExecutionId);
    }

    [TestMethod]
    public async Task OpenGenericServicesShareTheCallingJobsScopedLogger()
    {
        var storage = new TestStorage();
        var registrations = new ServiceCollection();
        registrations.AddJobLoggerCore(o => o.FlushInterval = TimeSpan.FromMilliseconds(5));
        registrations.AddSingleton<IJobLogStorage>(storage);
        registrations.AddScoped(typeof(ImportService<>));
        await using var services = registrations.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        var service = scope.ServiceProvider.GetRequiredService<ImportService<JobA>>();
        Assert.AreSame(logger, service.Logger);
        await logger.Execution.BeginAsync(typeof(JobA));
        service.Import();
        var report = await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded);
        Assert.IsTrue(storage.Entries[report.Id].Any(e => e.Message == "Imported from shared service"));
    }

    [TestMethod]
    public async Task AllProvidersReceiveTheSameOrderedEntries()
    {
        var first = new TestStorage("first");
        var second = new TestStorage("second");
        await using var services = CreateServices(first, second);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        await logger.Execution.BeginAsync(typeof(JobA));
        await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Task.Run(() => logger.LogInformation("Item {Index}", i))));
        var report = await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded, "Done");
        Assert.AreEqual(202, first.Entries[report.Id].Count);
        CollectionAssert.AreEqual(first.Entries[report.Id].ToArray(), second.Entries[report.Id].ToArray());
        CollectionAssert.AreEqual(Enumerable.Range(1, 202).Select(i => (long)i).ToArray(), first.Entries[report.Id].Select(e => e.Sequence).ToArray());
        Assert.IsTrue(report.StorageResults.All(s => s.Succeeded && s.EntriesWritten == 202));
        Assert.IsTrue(first.WriteCalls < 202);
        Assert.IsTrue(report.Summary!.Contains("first: saved 202 entries", StringComparison.Ordinal));
        Assert.IsTrue(report.Summary.Contains("second: saved 202 entries", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ProviderFailuresDoNotPreventOtherProvidersFromReceivingLogs()
    {
        var good = new TestStorage("good");
        var bad = new TestStorage("bad")
        {
            FailWrite = true
        };
        var unavailable = new TestStorage("unavailable")
        {
            FailCreate = true
        };
        await using var services = CreateServices(good, bad, unavailable);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        await logger.Execution.BeginAsync(typeof(JobA));
        logger.LogError("important message");
        var run = await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded);
        Assert.AreEqual(3, good.Entries[run.Id].Count);
        Assert.IsTrue(run.StorageResults.Single(s => s.Name == "good").Succeeded);
        Assert.IsFalse(run.StorageResults.Single(s => s.Name == "bad").Succeeded);
        Assert.IsTrue(run.Summary!.Contains("bad: FAILED", StringComparison.Ordinal));
        Assert.IsTrue(run.Summary.Contains("unavailable: FAILED", StringComparison.Ordinal));
        Assert.AreEqual(run.Summary, good.Runs[run.Id].Summary);
    }

    [TestMethod]
    public async Task CompletionFailuresAppearInTheCmsSummaryAndHealthyProviderReports()
    {
        var good = new TestStorage("good");
        var bad = new TestStorage("bad")
        {
            FailCompletion = true
        };
        await using var services = CreateServices(good, bad);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        await logger.Execution.BeginAsync(typeof(JobA));
        var run = await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded);
        Assert.IsTrue(run.Summary!.Contains("bad: FAILED", StringComparison.Ordinal));
        Assert.AreEqual(run.Summary, good.Runs[run.Id].Summary);
    }

    [TestMethod]
    public async Task UnfinishedScopeIsReportedAsInterruptedAndReleasesStatistics()
    {
        var storage = new TestStorage();
        using var services = CreateServices(storage);
        var scope = services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        var run = await logger.Execution.BeginAsync(typeof(JobA));
        logger.Statistics = new object();
        logger.LogWarning("unfinished");
        scope.Dispose(); // CMS uses synchronous scope disposal.
        Assert.AreEqual(JobRunOutcome.Interrupted, storage.Runs[run.Id].Outcome);
        Assert.IsNull(logger.Statistics);
    }

    [TestMethod]
    public async Task ALoggerCannotStartAnExecutionForAnotherJobType()
    {
        await using var services = CreateServices(new TestStorage());
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        await Assert.ThrowsExceptionAsync<ArgumentException>(() => logger.Execution.BeginAsync(typeof(JobB)));
        Assert.IsNull(logger.ExecutionId);
        Assert.IsFalse(logger is IJobLogger<object>);
    }

    [TestMethod]
    public async Task ReusingAnExecutionScopeForTheSameJobTypeIsRejected()
    {
        await using var services = CreateServices(new TestStorage());
        await using var scope = services.CreateAsyncScope();
        var execution = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>().Execution;
        await execution.BeginAsync(typeof(JobA));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => execution.BeginAsync(typeof(JobA)));
        await execution.CompleteAsync(JobRunOutcome.Succeeded);
    }

    [TestMethod]
    public async Task MissingOrDuplicateProviderRegistrationsFailClearly()
    {
        await using var noStorage = CreateServices();
        await using var empty = noStorage.CreateAsyncScope();
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => empty.ServiceProvider.GetRequiredService<IJobLogger<JobA>>().Execution.BeginAsync(typeof(JobA)));
        await using var duplicates = CreateServices(new TestStorage("same"), new TestStorage("same"));
        await using var duplicateScope = duplicates.CreateAsyncScope();
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => duplicateScope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>().Execution.BeginAsync(typeof(JobA)));
    }

    [TestMethod]
    public async Task MicrosoftLoggerReceivesOriginalStateFormatterExceptionAndScope()
    {
        var storage = new TestStorage();
        var forwarded = new CapturingLogger<JobA>();
        var registrations = new ServiceCollection();
        registrations.AddJobLoggerCore(o => o.FlushInterval = TimeSpan.FromMilliseconds(5));
        registrations.AddSingleton<IJobLogStorage>(storage);
        registrations.AddSingleton<ILogger<JobA>>(forwarded);
        await using var services = registrations.BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        await logger.Execution.BeginAsync(typeof(JobA));
        var state = new object();
        var failure = new InvalidOperationException("failure");
        Func<object, Exception?, string> formatter = (_, _) => "formatted message";
        var eventId = new EventId(42, "Import");
        using (logger.BeginScope("scope value"))
        {
            await Task.Yield();
            logger.Log(LogLevel.Error, eventId, state, failure, formatter);
        }

        var report = await logger.Execution.CompleteAsync(JobRunOutcome.Failed);
        Assert.AreSame(state, forwarded.State);
        Assert.AreSame(failure, forwarded.Exception);
        Assert.AreSame(formatter, forwarded.Formatter);
        Assert.AreEqual(eventId, forwarded.EventId);
        Assert.IsTrue(forwarded.ScopeDisposed);
        var captured = storage.Entries[report.Id].Single(e => e.EventId == 42);
        Assert.AreEqual("formatted message", captured.Message);
        CollectionAssert.AreEqual(new[] { "scope value" }, captured.Scopes.ToArray());
        Assert.IsTrue(captured.Exception!.Contains("failure", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ReportLevelsAreIndependentOfMicrosoftLoggerFiltering()
    {
        var registrations = new ServiceCollection();
        var storage = new TestStorage();
        registrations.AddLogging(builder => builder.SetMinimumLevel(LogLevel.None));
        registrations.AddJobLoggerCore(o =>
        {
            o.FlushInterval = TimeSpan.FromMilliseconds(5);
            o.MinimumLevel = LogLevel.Debug;
        });
        registrations.AddSingleton<IJobLogStorage>(storage);
        await using var services = registrations.BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobA>>();
        Assert.IsFalse(logger.IsEnabled(LogLevel.Debug));
        await logger.Execution.BeginAsync(typeof(JobA));
        Assert.IsTrue(logger.IsEnabled(LogLevel.Debug));
        logger.LogDebug("debug report");
        logger.LogTrace("filtered trace");
        var report = await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded);
        Assert.IsTrue(storage.Entries[report.Id].Any(e => e.Message == "debug report"));
        Assert.IsFalse(storage.Entries[report.Id].Any(e => e.Message == "filtered trace"));
    }

    internal sealed class JobA
    {
    }

    internal sealed class JobB
    {
    }

    internal sealed class ImportService<TJob>(IJobLogger<TJob> logger)
    {
        public IJobLogger<TJob> Logger { get; } = logger;

        public void Import()
        {
            Logger.LogInformation("Imported from shared service");
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public object? State;
        public Exception? Exception;
        public object? Formatter;
        public EventId EventId;
        public bool ScopeDisposed;
        public bool IsEnabled(LogLevel level)
        {
            return true;
        }

        public IDisposable BeginScope<TState>(TState state)
            where TState : notnull
        {
            return new Callback(() => ScopeDisposed = true);
        }

        public void Log<TState>(LogLevel level, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            State = state;
            EventId = eventId;
            Exception = exception;
            Formatter = formatter;
        }

        private sealed class Callback(Action callback) : IDisposable
        {
            public void Dispose()
            {
                callback();
            }
        }
    }

    internal sealed class TestUrlProvider : IJobLogUrlProvider
    {
        public string GetViewerUrl(Guid runId, string storageName)
        {
            return $"/joblogs/{runId}?storage={storageName}";
        }
    }
}
