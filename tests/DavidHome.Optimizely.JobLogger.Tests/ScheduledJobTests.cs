using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
#if NET8_0
using ScheduledJobAttribute = EPiServer.PlugIn.ScheduledPlugInAttribute;
#else
using ScheduledJobAttribute = EPiServer.Scheduler.ScheduledJobAttribute;
#endif

namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
public sealed class ScheduledJobTests
{
    private const string CatalogJobId = "f11a286f-ebd0-42d8-a52d-1051c9391dea";

    [TestMethod]
    public async Task CompletionPublishesOneLinkAndRendersStatisticsBeforeReleasingThem()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<SuccessfulJob>>();
        var job = new SuccessfulJob(logger) { ScheduledJobId = Guid.Parse(CatalogJobId) };
        var statuses = new List<string>();
        job.StatusChanged += (_, args) => statuses.Add(args.Message);
        var summary = await Task.Run(job.Execute);
        Assert.AreEqual(1, statuses.Count);
        Assert.AreEqual($"View live job logs: /joblogs/{logger.ExecutionId}?storage=Test", statuses[0]);
        Assert.IsTrue(summary.Contains("Processed 5", StringComparison.Ordinal));
        Assert.IsTrue(summary.Contains("Test: saved", StringComparison.Ordinal));
        Assert.IsTrue(summary.Contains("<br />Execution:", StringComparison.Ordinal));
        Assert.IsTrue(summary.Contains("View logs (Test)", StringComparison.Ordinal));
        Assert.IsNull(logger.Statistics);
        var run = storage.Runs[logger.ExecutionId!.Value];
        Assert.AreEqual(JobRunOutcome.Succeeded, run.Outcome);
        Assert.AreEqual("Catalog import", run.DisplayName);
        Assert.AreEqual(Guid.Parse(CatalogJobId), run.ScheduledJobId);
    }

    [TestMethod]
    public async Task DefaultReportLinksToEachSavedCopyAndSkipsAnUnreachableProvider()
    {
        var unavailable = new TestStorage("Offline") { FailCreate = true };
        var primary = new TestStorage("Primary");
        var archive = new TestStorage("Archive");
        await using var services = JobLoggerTests.CreateServices(unavailable, primary, archive);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<MinimalJob>>();
        var job = new MinimalJob(logger);
        var statuses = new List<string>();
        job.StatusChanged += (_, args) => statuses.Add(args.Message);

        var summary = await Task.Run(job.Execute);

        var id = logger.ExecutionId!.Value;
        Assert.AreEqual($"View live job logs: /joblogs/{id}?storage=Primary", statuses.Single());
        StringAssert.StartsWith(summary, "Succeeded: Execution completed.");
        StringAssert.Contains(summary, "Offline: FAILED");
        Assert.IsFalse(summary.Contains("?storage=Offline", StringComparison.Ordinal));
        foreach (var storage in new[] { primary, archive })
        {
            StringAssert.Contains(summary, $"{storage.Name}: saved 3 entries");
            StringAssert.Contains(summary, $"href=\"/joblogs/{id}?storage={storage.Name}\"");
            Assert.AreEqual("Working", storage.Entries[id][1].Message);
        }
    }

    [TestMethod]
    public async Task AllStoragesOfflineStillReturnsAnHonestReportWithoutBrokenLinks()
    {
        await using var services = JobLoggerTests.CreateServices(new TestStorage { FailCreate = true });
        await using var scope = services.CreateAsyncScope();
        var job = new MinimalJob(scope.ServiceProvider.GetRequiredService<IJobLogger<MinimalJob>>());
        var statuses = new List<string>();
        job.StatusChanged += (_, args) => statuses.Add(args.Message);

        var summary = await Task.Run(job.Execute);

        Assert.AreEqual("Live job logs are unavailable.", statuses.Single());
        StringAssert.Contains(summary, "Succeeded");
        StringAssert.Contains(summary, "Test: FAILED");
        Assert.IsFalse(summary.Contains("href=", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LinkGenerationFailureDoesNotSuppressTheJobOrItsSummary()
    {
        var storage = new TestStorage();
        var registrations = new ServiceCollection();
        registrations.AddJobLoggerCore(o => o.FlushInterval = TimeSpan.FromMilliseconds(5));
        registrations.AddSingleton<IJobLogStorage>(storage);
        registrations.AddSingleton<IJobLogUrlProvider, BrokenUrls>();
        await using var services = registrations.BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var job = new MinimalJob(scope.ServiceProvider.GetRequiredService<IJobLogger<MinimalJob>>());
        var statuses = new List<string>();
        job.StatusChanged += (_, args) => statuses.Add(args.Message);

        var summary = await Task.Run(job.Execute);

        Assert.AreEqual("Live job logs are unavailable.", statuses.Single());
        StringAssert.Contains(summary, "Succeeded");
        StringAssert.Contains(summary, "Test: saved");
        Assert.IsTrue(storage.Entries.Values.Single().Any(e => e.Message == "Working"));
    }

    [TestMethod]
    public async Task StopCancelsUnderlyingWorkAndDrainsLogsWithAnIndependentStorageToken()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<CancellableJob>>();
        var job = new CancellableJob(logger);
        var statuses = new List<string>();
        job.StatusChanged += (_, args) => statuses.Add(args.Message);
        var execution = Task.Run(job.Execute);
        await job.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        job.Stop();
        var summary = await execution.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsTrue(job.Finished);
        Assert.AreEqual($"View live job logs: /joblogs/{logger.ExecutionId}?storage=Test", statuses.Single());
        StringAssert.Contains(summary, "View logs (Test)");
        Assert.IsTrue(summary.Contains("Cancelled", StringComparison.Ordinal));
        var run = storage.Runs[logger.ExecutionId!.Value];
        Assert.AreEqual(JobRunOutcome.Cancelled, run.Outcome);
        Assert.IsTrue(run.StorageResults.All(s => s.Succeeded));
        Assert.IsNull(logger.Statistics);
    }

    [TestMethod]
    public async Task AJobCannotClaimAnotherJobsLogger()
    {
        await using var services = JobLoggerTests.CreateServices(new TestStorage());
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<FirstJob>>();
        var error = Assert.ThrowsException<InvalidOperationException>(() => new MismatchedJob(logger));
        StringAssert.Contains(error.Message, "ReportScheduledJobBase<MismatchedJob>");
        Assert.IsNull(logger.ExecutionId);
        Assert.IsFalse(logger.CancellationToken.IsCancellationRequested);
    }

    [TestMethod]
    public async Task StoppingOneJobInASharedScopeLeavesTheOtherJobRunning()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var first = scope.ServiceProvider.GetRequiredService<IJobLogger<FirstJob>>();
        var second = scope.ServiceProvider.GetRequiredService<IJobLogger<SecondJob>>();
        var stopped = new FirstJob(first);
        var running = new SecondJob(second);
        var firstStatuses = new List<string>();
        var secondStatuses = new List<string>();
        stopped.StatusChanged += (_, args) => firstStatuses.Add(args.Message);
        running.StatusChanged += (_, args) => secondStatuses.Add(args.Message);
        var timeout = TimeSpan.FromSeconds(10);

        var firstTask = Task.Run(stopped.Execute);
        var secondTask = Task.Run(running.Execute);
        try
        {
            await Task.WhenAll(stopped.Started.Task, running.Started.Task).WaitAsync(timeout);
            Assert.AreNotSame(first.Execution, second.Execution);
            Assert.AreNotEqual(first.ExecutionId, second.ExecutionId);
            Assert.AreNotEqual(first.CancellationToken, second.CancellationToken);

            stopped.Stop();
            var firstSummary = await firstTask.WaitAsync(timeout);
            StringAssert.Contains(firstSummary, "Cancelled: Processed FirstJob");
            Assert.IsFalse(second.CancellationToken.IsCancellationRequested);
            Assert.AreEqual(JobRunOutcome.Running, second.Execution.Run!.Outcome);
            Assert.IsNull(first.Statistics);
            Assert.IsNotNull(second.Statistics);
            running.Release.SetResult();
            var secondSummary = await secondTask.WaitAsync(timeout);
            StringAssert.Contains(secondSummary, "Succeeded: Processed SecondJob");

            Assert.AreEqual(2, storage.Runs.Count);
            AssertReport<FirstJob>(first, firstStatuses, firstSummary, JobRunOutcome.Cancelled);
            AssertReport<SecondJob>(second, secondStatuses, secondSummary, JobRunOutcome.Succeeded);
        }
        finally
        {
            stopped.Release.TrySetResult();
            running.Release.TrySetResult();
            await Task.WhenAll(firstTask, secondTask).WaitAsync(timeout);
        }

        void AssertReport<TJob>(IJobLogger<TJob> logger, List<string> statuses, string summary, JobRunOutcome outcome)
        {
            var id = logger.ExecutionId!.Value;
            Assert.AreEqual($"View live job logs: /joblogs/{id}?storage=Test", statuses.Single());
            StringAssert.Contains(summary, $"href=\"/joblogs/{id}?storage=Test\"");
            Assert.AreEqual(outcome, storage.Runs[id].Outcome);
            var entries = storage.Entries[id];
            Assert.IsTrue(entries.All(entry => entry.Category == typeof(TJob).FullName));
            Assert.IsTrue(entries.Any(entry => entry.Message == $"Working on {typeof(TJob).Name}"));
            CollectionAssert.AreEqual(Enumerable.Range(1, entries.Count).Select(i => (long)i).ToArray(),
                entries.Select(entry => entry.Sequence).ToArray());
        }
    }

    [TestMethod]
    public async Task StopBeforeExecutePreventsTheJobBodyFromStarting()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var job = new CancellableJob(scope.ServiceProvider.GetRequiredService<IJobLogger<CancellableJob>>());
        job.Stop();
        var summary = await Task.Run(job.Execute);
        Assert.IsFalse(job.Started.Task.IsCompleted);
        Assert.IsTrue(summary.Contains("Cancelled", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task GlobalFailureIsLoggedSummarizedAndRethrownSoCmsRecordsFailed()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<CrashingJob>>();
        var job = new CrashingJob(logger);
        var statuses = new List<string>();
        job.StatusChanged += (_, args) => statuses.Add(args.Message);
        var exception = await Assert.ThrowsExceptionAsync<JobExecutionException>(() => Task.Run(job.Execute));
        Assert.AreEqual($"View live job logs: /joblogs/{logger.ExecutionId}?storage=Test", statuses.Single());
        StringAssert.Contains(exception.Message, "View logs (Test)");
        Assert.IsInstanceOfType<InvalidOperationException>(exception.OriginalException);
        Assert.AreSame(exception.OriginalException, exception.GetBaseException());
        Assert.IsNull(exception.InnerException, "CMS appends the inner message without encoding it.");
        Assert.IsTrue(exception.Message.Contains("Failed", StringComparison.Ordinal));
        Assert.IsTrue(exception.Message.Contains("Processed 3", StringComparison.Ordinal));
        var run = storage.Runs[logger.ExecutionId!.Value];
        Assert.AreEqual(JobRunOutcome.Failed, run.Outcome);
        Assert.IsTrue(storage.Entries[run.Id].Any(e => e.Exception?.Contains("global crash", StringComparison.Ordinal) == true));
        Assert.IsNull(logger.Statistics);
    }

    [TestMethod]
    public async Task UnrelatedCancellationExceptionIsReportedAsFailure()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<UnexpectedCancellationJob>>();
        var job = new UnexpectedCancellationJob(logger);
        await Assert.ThrowsExceptionAsync<JobExecutionException>(() => Task.Run(job.Execute));
        Assert.AreEqual(JobRunOutcome.Failed, storage.Runs[logger.ExecutionId!.Value].Outcome);
    }

    [TestMethod]
    public async Task AThrowingSummaryGetterCannotLoseTheExecutionOrItsStatisticsCleanup()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobLoggerTests.JobA>>();
        await logger.Execution.BeginAsync(typeof(JobLoggerTests.JobA));
        logger.Statistics = new BrokenStatistics();
        logger.SummaryTemplate = "{{Count}}";
        var run = await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded);
        Assert.AreEqual(JobRunOutcome.Failed, run.Outcome);
        Assert.IsTrue(run.Summary!.Contains("Summary rendering failed", StringComparison.Ordinal));
        Assert.IsNull(logger.Statistics);
        Assert.AreEqual(JobRunOutcome.Failed, storage.Runs[run.Id].Outcome);
    }

    private sealed class BrokenUrls : IJobLogUrlProvider
    {
        public string GetViewerUrl(Guid runId, string storageName)
        {
            throw new InvalidOperationException("No module route.");
        }
    }

    private abstract class WaitingJob<TJob>(IJobLogger<TJob> logger) : ReportScheduledJobBase<TJob>(logger)
        where TJob : WaitingJob<TJob>
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            Logger.Statistics = new
            {
                Name = typeof(TJob).Name
            };
            Logger.SummaryTemplate = "Processed {{Name}}";
            Logger.LogInformation("Working on {Job}", typeof(TJob).Name);
            Started.SetResult();
            await Release.Task.WaitAsync(cancellationToken);
            Logger.LogInformation("Completed {Job}", typeof(TJob).Name);
        }
    }

    private sealed class FirstJob(IJobLogger<FirstJob> logger) : WaitingJob<FirstJob>(logger)
    {
    }

    private sealed class SecondJob(IJobLogger<SecondJob> logger) : WaitingJob<SecondJob>(logger)
    {
    }

    private sealed class MismatchedJob(IJobLogger<FirstJob> logger) : WaitingJob<FirstJob>(logger)
    {
    }

    private sealed class MinimalJob(IJobLogger<MinimalJob> logger) : ReportScheduledJobBase<MinimalJob>(logger)
    {
        protected override Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            Logger.LogInformation("Working");
            return Task.CompletedTask;
        }
    }

    [ScheduledJob(DisplayName = "Catalog import", GUID = CatalogJobId)]
    private sealed class SuccessfulJob(IJobLogger<SuccessfulJob> logger) : ReportScheduledJobBase<SuccessfulJob>(logger)
    {
        protected override Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            Logger.Statistics = new
            {
                Count = 5
            };
            Logger.SummaryTemplate = "Processed {{Count}}";
            Logger.LogInformation("five records imported");
            return Task.CompletedTask;
        }
    }

    private sealed class CancellableJob(IJobLogger<CancellableJob> logger) : ReportScheduledJobBase<CancellableJob>(logger)
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Finished;
        protected override async Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            Logger.Statistics = new object();
            Started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            finally
            {
                Finished = true;
            }
        }
    }

    private sealed class CrashingJob(IJobLogger<CrashingJob> logger) : ReportScheduledJobBase<CrashingJob>(logger)
    {
        protected override Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            Logger.Statistics = new
            {
                Count = 3
            };
            Logger.SummaryTemplate = "Processed {{Count}}";
            throw new InvalidOperationException("global crash");
        }
    }

    private sealed class UnexpectedCancellationJob(IJobLogger<UnexpectedCancellationJob> logger) : ReportScheduledJobBase<UnexpectedCancellationJob>(logger)
    {
        protected override Task ExecuteJobAsync(CancellationToken cancellationToken)
        {
            throw new OperationCanceledException("other operation cancelled");
        }
    }

    private sealed class BrokenStatistics
    {
        public int Count
        {
            get
            {
                throw new InvalidOperationException("getter failed");
            }
        }
    }
}
