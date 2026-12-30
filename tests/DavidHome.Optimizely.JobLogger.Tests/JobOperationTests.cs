using System.Collections.Concurrent;
using System.Diagnostics;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.ApplicationInsights;
using Microsoft.ApplicationInsights.Channel;
using Microsoft.ApplicationInsights.DataContracts;
using Microsoft.ApplicationInsights.Extensibility;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
public sealed class JobOperationTests
{
    [TestMethod]
    public async Task ScheduledJobRecordsDurationAndCorrelatesNestedLogsWithoutLeakingActivity()
    {
        using var fixture = new TelemetryFixture();
        await using var services = CreateServices(fixture.Client);
        using var parent = new Activity("parent").Start();
        await using var scope = services.CreateAsyncScope();
        var job = new SuccessfulJob(scope.ServiceProvider.GetRequiredService<IJobLogger<SuccessfulJob>>());
        await Task.Run(job.Execute);
        Assert.AreSame(parent, Activity.Current);
        var request = fixture.Channel.Items.OfType<RequestTelemetry>().Single();
        Assert.AreEqual("Scheduled job: Telemetry job", request.Name);
        Assert.AreEqual(true, request.Success);
        Assert.AreEqual("200", request.ResponseCode);
        Assert.AreEqual("Succeeded", request.Properties["JobOutcome"]);
        Assert.IsTrue(request.Duration > TimeSpan.Zero);
        var traces = fixture.Channel.Items.OfType<TraceTelemetry>().Where(trace => trace.Message.StartsWith("job trace", StringComparison.Ordinal)).ToArray();
        Assert.AreEqual(2, traces.Length);
        Assert.IsTrue(traces.All(trace => trace.Context.Operation.Id == request.Context.Operation.Id));
        Assert.IsTrue(traces.All(trace => trace.Context.Operation.ParentId == request.Id));
        Assert.AreEqual(parent.TraceId.ToString(), request.Context.Operation.Id);
    }

    [TestMethod]
    public async Task ConcurrentExecutionsOfTheSameJobHaveDistinctOperations()
    {
        using var fixture = new TelemetryFixture();
        await using var services = CreateServices(fixture.Client);
        async Task ExecuteAsync()
        {
            await using var scope = services.CreateAsyncScope();
            var job = new SuccessfulJob(scope.ServiceProvider.GetRequiredService<IJobLogger<SuccessfulJob>>());
            await Task.Run(job.Execute);
        }

        await Task.WhenAll(ExecuteAsync(), ExecuteAsync());
        var requests = fixture.Channel.Items.OfType<RequestTelemetry>().ToArray();
        Assert.AreEqual(2, requests.Length);
        Assert.AreNotEqual(requests[0].Properties["JobExecutionId"], requests[1].Properties["JobExecutionId"]);
        Assert.AreNotEqual(requests[0].Context.Operation.Id, requests[1].Context.Operation.Id);
        Assert.IsTrue(requests.All(request => request.Success == true));
        Assert.IsNull(Activity.Current);
    }

    [TestMethod]
    public async Task DifferentJobsInOneScopeKeepTheirOwnTelemetry()
    {
        using var fixture = new TelemetryFixture();
        await using var services = CreateServices(fixture.Client);
        await using var scope = services.CreateAsyncScope();
        var successful = scope.ServiceProvider.GetRequiredService<IJobLogger<SuccessfulJob>>();
        var failed = scope.ServiceProvider.GetRequiredService<IJobLogger<FailedJob>>();

        await Task.WhenAll(Task.Run(new SuccessfulJob(successful).Execute),
            Assert.ThrowsExceptionAsync<JobExecutionException>(() => Task.Run(new FailedJob(failed).Execute)));

        var requests = fixture.Channel.Items.OfType<RequestTelemetry>().ToDictionary(r => r.Properties["JobExecutionId"]);
        var success = requests[successful.ExecutionId!.Value.ToString()];
        var failure = requests[failed.ExecutionId!.Value.ToString()];
        Assert.AreNotEqual(success.Context.Operation.Id, failure.Context.Operation.Id);
        var traces = fixture.Channel.Items.OfType<TraceTelemetry>().Where(t => t.Message.StartsWith("job trace", StringComparison.Ordinal)).ToArray();
        Assert.AreEqual(2, traces.Length);
        Assert.IsTrue(traces.All(t => t.Context.Operation.ParentId == success.Id));
        var exception = fixture.Channel.Items.OfType<ExceptionTelemetry>().Single();
        Assert.AreEqual(failure.Id, exception.Context.Operation.ParentId);
        Assert.AreEqual(failed.ExecutionId.Value.ToString(), exception.Properties["JobExecutionId"]);
    }

    [TestMethod]
    public async Task UnhandledExceptionIsAttachedToFailedOperationAndPreservedForCms()
    {
        using var fixture = new TelemetryFixture();
        await using var services = CreateServices(fixture.Client);
        await using var scope = services.CreateAsyncScope();
        var job = new FailedJob(scope.ServiceProvider.GetRequiredService<IJobLogger<FailedJob>>());
        var exception = await Assert.ThrowsExceptionAsync<JobExecutionException>(() => Task.Run(job.Execute));
        Assert.IsInstanceOfType<InvalidOperationException>(exception.OriginalException);
        var request = fixture.Channel.Items.OfType<RequestTelemetry>().Single();
        var error = fixture.Channel.Items.OfType<ExceptionTelemetry>().Single();
        Assert.AreEqual(false, request.Success);
        Assert.AreEqual("500", request.ResponseCode);
        Assert.AreEqual("Failed", request.Properties["JobOutcome"]);
        Assert.AreSame(exception.OriginalException, error.Exception);
        Assert.AreEqual(request.Context.Operation.Id, error.Context.Operation.Id);
        Assert.AreEqual(request.Id, error.Context.Operation.ParentId);
        Assert.IsNull(Activity.Current);
    }

    [TestMethod]
    public async Task CancellationClosesOperationWithCancelledOutcomeAndNoExceptionTelemetry()
    {
        using var fixture = new TelemetryFixture();
        await using var services = CreateServices(fixture.Client);
        await using var scope = services.CreateAsyncScope();
        var job = new CancelledJob(scope.ServiceProvider.GetRequiredService<IJobLogger<CancelledJob>>());
        var execution = Task.Run(job.Execute);
        await job.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        job.Stop();
        await execution.WaitAsync(TimeSpan.FromSeconds(5));
        var request = fixture.Channel.Items.OfType<RequestTelemetry>().Single();
        Assert.AreEqual(false, request.Success);
        Assert.AreEqual("499", request.ResponseCode);
        Assert.AreEqual("Cancelled", request.Properties["JobOutcome"]);
        Assert.AreEqual(0, fixture.Channel.Items.OfType<ExceptionTelemetry>().Count());
        Assert.IsNull(Activity.Current);
    }

    [TestMethod]
    public async Task JsonCanDisableTelemetryOrExplicitExceptionTracking()
    {
        foreach (var enabled in new[]
        {
            false,
            true
        }

        )
        {
            using var fixture = new TelemetryFixture();
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["DavidHome:JobLogger:ApplicationInsights:Enabled"] = enabled.ToString(), ["DavidHome:JobLogger:ApplicationInsights:TrackExceptions"] = "false", ["DavidHome:JobLogger:ApplicationInsights:OperationNamePrefix"] = "Configured: " }).Build();
            await using var services = CreateServices(fixture.Client, configuration);
            await using var scope = services.CreateAsyncScope();
            var job = new FailedJob(scope.ServiceProvider.GetRequiredService<IJobLogger<FailedJob>>());
            await Assert.ThrowsExceptionAsync<JobExecutionException>(() => Task.Run(job.Execute));
            Assert.AreEqual(enabled ? 1 : 0, fixture.Channel.Items.OfType<RequestTelemetry>().Count());
            Assert.AreEqual(0, fixture.Channel.Items.OfType<ExceptionTelemetry>().Count());
            if (enabled)
            {
                Assert.AreEqual("Configured: FailedJob", fixture.Channel.Items.OfType<RequestTelemetry>().Single().Name);
            }
        }
    }

    [TestMethod]
    public async Task CustomProvidersNestAndFailuresCannotChangeBusinessOutcome()
    {
        var events = new List<string>();
        var services = new ServiceCollection();
        services.AddJobLoggerCore(options => options.FlushInterval = TimeSpan.FromMilliseconds(5));
        services.AddSingleton<IJobLogStorage>(new TestStorage());
        services.AddScoped<IJobOperationProvider>(_ => new RecordingProvider("first", events));
        services.AddScoped<IJobOperationProvider>(_ => new BrokenProvider());
        services.AddScoped<IJobOperationProvider>(_ => new RecordingProvider("last", events, failComplete: true));
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var execution = scope.ServiceProvider.GetRequiredService<IJobLogger<SuccessfulJob>>().Execution;
        await execution.BeginAsync(typeof(SuccessfulJob));
        var run = await execution.RunInOperationAsync(_ => execution.CompleteAsync(JobRunOutcome.Succeeded));
        Assert.AreEqual(JobRunOutcome.Succeeded, run.Outcome);
        CollectionAssert.AreEqual(new[] { "first:start", "last:start", "last:complete:Succeeded", "last:dispose", "first:complete:Succeeded", "first:dispose" }, events);
    }

    [TestMethod]
    public async Task StorageFailuresAreCorrelatedWithTheJobOperation()
    {
        using var fixture = new TelemetryFixture();
        await using var services = CreateServices(fixture.Client, storage: new TestStorage { FailWrite = true });
        await using var scope = services.CreateAsyncScope();
        var job = new SuccessfulJob(scope.ServiceProvider.GetRequiredService<IJobLogger<SuccessfulJob>>());
        await Task.Run(job.Execute);
        var request = fixture.Channel.Items.OfType<RequestTelemetry>().Single();
        var errors = fixture.Channel.Items.OfType<TraceTelemetry>().Where(trace => trace.Message.StartsWith("Job log storage", StringComparison.Ordinal)).ToArray();
        Assert.IsTrue(errors.Length > 0);
        Assert.IsTrue(errors.All(error => error.Context.Operation.Id == request.Context.Operation.Id));
        Assert.IsTrue(errors.All(error => error.Context.Operation.ParentId == request.Id));
        Assert.AreEqual("False", request.Properties["Storage.Test.Succeeded"]);
        Assert.AreEqual(true, request.Success);
    }

    private static ServiceProvider CreateServices(TelemetryClient client, IConfiguration? configuration = null, TestStorage? storage = null)
    {
        var services = new ServiceCollection();
        if (configuration is not null)
        {
            services.AddSingleton(configuration);
        }

        services.AddSingleton(client);
        services.AddLogging(logging => logging.AddProvider(new TelemetryLogProvider(client)));
        services.AddJobLoggerCore(options => options.FlushInterval = TimeSpan.FromMilliseconds(5)).AddApplicationInsightsOperations();
        services.AddSingleton<IJobLogStorage>(storage ?? new TestStorage());
        services.AddSingleton<IJobLogUrlProvider, JobLoggerTests.TestUrlProvider>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private sealed class SuccessfulJob(IJobLogger<SuccessfulJob> logger) : ReportScheduledJobBase<SuccessfulJob>(logger)
    {
        protected override string JobDisplayName
        {
            get
            {
                return "Telemetry job";
            }
        }

        protected override async Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            Logger.LogInformation("job trace before await");
            await Task.Delay(10, cancellationToken);
            await Task.Run(() => Logger.LogInformation("job trace inside nested task"), cancellationToken);
        }
    }

    private sealed class FailedJob(IJobLogger<FailedJob> logger) : ReportScheduledJobBase<FailedJob>(logger)
    {
        protected override Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            throw new InvalidOperationException("business operation failed");
        }
    }

    private sealed class CancelledJob(IJobLogger<CancelledJob> logger) : ReportScheduledJobBase<CancelledJob>(logger)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            Started.SetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    private sealed class TelemetryFixture : IDisposable
    {
        private readonly TelemetryConfiguration _configuration;
        public CapturingChannel Channel { get; } = new();
        public TelemetryClient Client
        {
            get;
        }

        public TelemetryFixture()
        {
            _configuration = new TelemetryConfiguration
            {
                ConnectionString = "InstrumentationKey=11111111-1111-1111-1111-111111111111",
                TelemetryChannel = Channel
            };
            _configuration.TelemetryInitializers.Add(new OperationCorrelationTelemetryInitializer());
            Client = new TelemetryClient(_configuration);
        }

        public void Dispose()
        {
            _configuration.Dispose();
        }
    }

    private sealed class CapturingChannel : ITelemetryChannel
    {
        public ConcurrentQueue<ITelemetry> Items { get; } = new();
        public bool? DeveloperMode
        {
            get; set;
        }
        public string EndpointAddress { get; set; } = string.Empty;

        public void Send(ITelemetry item)
        {
            Items.Enqueue(item);
        }

        public void Flush()
        {
        }

        public void Dispose()
        {
        }
    }

    private sealed class TelemetryLogProvider(TelemetryClient client) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName)
        {
            return new TelemetryLogger(client);
        }

        public void Dispose()
        {
        }

        private sealed class TelemetryLogger(TelemetryClient telemetry) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                return null;
            }

            public bool IsEnabled(LogLevel logLevel)
            {
                return true;
            }

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                telemetry.TrackTrace(formatter(state, exception));
            }
        }
    }

    private sealed class RecordingProvider(string name, List<string> events, bool failComplete = false) : IJobOperationProvider
    {
        public IJobOperationScope StartOperation(JobRun run)
        {
            events.Add($"{name}:start");
            return new Scope(name, events, failComplete);
        }

        private sealed class Scope(string name, List<string> events, bool failComplete) : IJobOperationScope
        {
            public void Complete(JobRun run, Exception? exception = null)
            {
                events.Add($"{name}:complete:{run.Outcome}");
                if (failComplete)
                {
                    throw new IOException("telemetry completion failed");
                }
            }

            public void Dispose()
            {
                events.Add($"{name}:dispose");
            }
        }
    }

    private sealed class BrokenProvider : IJobOperationProvider
    {
        public IJobOperationScope StartOperation(JobRun run)
        {
            throw new IOException("telemetry start failed");
        }
    }
}
