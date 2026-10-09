using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;

namespace DavidHome.Optimizely.JobLogger.Tests;

internal sealed class TestStorage(string name = "Test") : IJobLogStorage
{
    public string Name { get; } = name;
    public ConcurrentDictionary<Guid, JobRun> Runs { get; } = new();
    public ConcurrentDictionary<Guid, List<JobLogEntry>> Entries { get; } = new();
    public bool FailCreate
    {
        get; init;
    }
    public bool FailWrite
    {
        get; init;
    }
    public bool FailCompletion
    {
        get; init;
    }

    public int WriteCalls;
    public Task<IJobLogWriter> CreateWriterAsync(JobRun run, CancellationToken cancellationToken = default)
    {
        if (FailCreate)
        {
            throw new IOException("Create failed.");
        }

        Runs[run.Id] = run;
        Entries[run.Id] = [];
        return Task.FromResult<IJobLogWriter>(new Writer(this, run.Id));
    }

    public Task<JobRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Runs.GetValueOrDefault(runId));
    }

    public Task<JobRunPage> ListRunsAsync(int pageSize = 50, string? continuationToken = null, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new JobRunPage(Runs.Values.OrderByDescending(r => r.StartedAt).Take(pageSize).ToArray()));
    }

    public async IAsyncEnumerable<JobLogStreamEvent> ReadAsync(Guid runId, long position = 0, bool follow = true, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        while (true)
        {
            JobLogEntry[] snapshot;
            lock (Entries[runId])
            {
                snapshot = Entries[runId].ToArray();
            }

            foreach (var entry in snapshot.Where(e => e.Sequence > position))
            {
                position = entry.Sequence;
                yield return new JobLogStreamEvent(position, Entry: entry);
            }

            var run = Runs[runId];
            yield return new JobLogStreamEvent(position, Run: run);
            if (!follow || run.Outcome != JobRunOutcome.Running)
            {
                yield break;
            }

            await Task.Delay(5, cancellationToken);
        }
    }

    private sealed class Writer(TestStorage storage, Guid id) : IJobLogWriter
    {
        public Task WriteAsync(IReadOnlyList<JobLogEntry> entries, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref storage.WriteCalls);
            if (storage.FailWrite)
            {
                throw new IOException("Write failed.");
            }

            lock (storage.Entries[id])
            {
                storage.Entries[id].AddRange(entries);
            }

            return Task.CompletedTask;
        }

        public Task UpdateRunAsync(JobRun run, CancellationToken cancellationToken = default)
        {
            if (storage.FailCompletion && run.Outcome != JobRunOutcome.Running)
            {
                throw new IOException("Completion failed.");
            }

            storage.Runs[id] = run;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
