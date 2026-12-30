using System.Threading.Channels;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DavidHome.Optimizely.JobLogger.Services;

/// <summary>Owns the log queue, writers, statistics and cancellation for one job type in a DI scope.</summary>
public sealed class JobExecutionContext<TJob> : IJobExecution, IDisposable, IAsyncDisposable
{
    private sealed class StorageState(IJobLogStorage storage)
    {
        public IJobLogStorage Storage { get; } = storage;
        public IJobLogWriter? Writer
        {
            get; set;
        }
        public long EntriesWritten
        {
            get; set;
        }
        public string? Error
        {
            get; set;
        }
        public bool LastUpdateSucceeded
        {
            get; set;
        }

        public JobStorageResult Snapshot()
        {
            return new(Storage.Name, EntriesWritten, Writer is not null && Error is null, Error);
        }
    }

    private readonly object _gate = new();
    private readonly JobLoggerOptions _options;
    private readonly StorageState[] _storage;
    private readonly ILogger<JobExecutionContext<TJob>> _diagnostics;
    private readonly TimeProvider _time;
    private readonly IJobLogUrlProvider? _urls;
    private readonly IJobOperationProvider[] _operationProviders;
    private readonly CancellationTokenSource _cancellation;
    private readonly Channel<JobLogEntry> _queue;
    private Task? _pump;
    private Task<JobRun>? _completion;
    private object? _statistics;
    private string? _summaryTemplate;
    private long _sequence;
    private bool _begun;
    private bool _operationStarted;
    private bool _finished;
    private bool _disposed;
    private volatile bool _accepting;
    public JobExecutionContext(IEnumerable<IJobLogStorage> storage, IOptions<JobLoggerOptions> options, ILogger<JobExecutionContext<TJob>> diagnostics, TimeProvider time, IJobLogUrlProvider? urls = null, IHostApplicationLifetime? lifetime = null, IEnumerable<IJobOperationProvider>? operationProviders = null)
    {
        _options = options.Value;
        _storage = storage.Select(s => new StorageState(s)).ToArray();
        _diagnostics = diagnostics;
        _time = time;
        _urls = urls;
        _operationProviders = operationProviders?.ToArray() ?? [];
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime?.ApplicationStopping ?? default);
        CancellationToken = _cancellation.Token;
        _queue = Channel.CreateBounded<JobLogEntry>(new BoundedChannelOptions(_options.QueueCapacity) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait, AllowSynchronousContinuations = false });
    }

    public JobRun? Run
    {
        get; private set;
    }
    public CancellationToken CancellationToken
    {
        get;
    }
    internal LoggerExternalScopeProvider Scopes { get; } = new();

    public object? Statistics
    {
        get
        {
            lock (_gate)
            {
                return _statistics;
            }
        }

        set
        {
            lock (_gate)
            {
                EnsureMutable();
                _statistics = value;
            }
        }
    }

    public string? SummaryTemplate
    {
        get
        {
            lock (_gate)
            {
                return _summaryTemplate;
            }
        }

        set
        {
            lock (_gate)
            {
                EnsureMutable();
                _summaryTemplate = value;
            }
        }
    }

    public bool IsEnabled(LogLevel level)
    {
        return _accepting && level != LogLevel.None && level >= _options.MinimumLevel;
    }

    public async Task<JobRun> BeginAsync(Type jobType, Guid? scheduledJobId = null, string? displayName = null)
    {
        CreateRun(jobType, scheduledJobId, displayName);
        return await InitializeStorageAsync().ConfigureAwait(false);
    }

    private void CreateRun(Type jobType, Guid? scheduledJobId, string? displayName)
    {
        ArgumentNullException.ThrowIfNull(jobType);
        if (jobType != typeof(TJob))
        {
            throw new ArgumentException($"This logger can only start executions of {typeof(TJob).FullName}.", nameof(jobType));
        }

        lock (_gate)
        {
            EnsureMutable();
            if (_begun)
            {
                throw new InvalidOperationException("Each execution of the same job type requires a new service scope.");
            }

            if (_storage.Length == 0)
            {
                throw new InvalidOperationException("Register at least one IJobLogStorage provider, such as Azure Blob storage.");
            }

            if (_storage.Any(s => string.IsNullOrWhiteSpace(s.Storage.Name)) || _storage.Select(s => s.Storage.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != _storage.Length)
            {
                throw new InvalidOperationException("Storage provider names must be nonempty and unique.");
            }

            _begun = true;
            var now = _time.GetUtcNow();
            Run = new JobRun
            {
                Id = CreateRunId(now),
                ScheduledJobId = scheduledJobId,
                JobType = jobType.FullName ?? jobType.Name,
                DisplayName = displayName ?? jobType.Name,
                StartedAt = now,
                LastUpdatedAt = now
            };
        }
    }

    private static Guid CreateRunId(DateTimeOffset timestamp)
    {
#if NET9_0_OR_GREATER
        return Guid.CreateVersion7(timestamp);
#else
        // RFC 9562 UUIDv7: 48-bit Unix milliseconds followed by version, variant and random bits.
        var milliseconds = timestamp.ToUnixTimeMilliseconds();
        ArgumentOutOfRangeException.ThrowIfNegative(milliseconds);
        Span<byte> bytes = stackalloc byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(bytes, milliseconds << 16);
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes[6..]);
        bytes[6] = (byte)((bytes[6] & 0x0f) | 0x70);
        bytes[8] = (byte)((bytes[8] & 0x3f) | 0x80);
        return new Guid(bytes, bigEndian: true);
#endif
    }

    private async Task<JobRun> InitializeStorageAsync()
    {
        await Task.WhenAll(_storage.Select(s => AttemptAsync(s, async token => s.Writer = await s.Storage.CreateWriterAsync(Run!, token)))).ConfigureAwait(false);
        Run = Run! with
        {
            StorageResults = Results()
        };
        // A separate pump keeps synchronous ILogger calls free of normal storage I/O.
        // A full bounded queue applies backpressure instead of dropping entries.
        _pump = Task.Run(PumpAsync);
        _accepting = true;
        Write(LogLevel.Information, Run.JobType, default, $"Started {Run.DisplayName} ({Run.Id}).", null);
        return Run;
    }

    public async Task<TResult> RunInOperationAsync<TResult>(Type jobType, Func<CancellationToken, Task<TResult>> action, Guid? scheduledJobId = null, string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        CreateRun(jobType, scheduledJobId, displayName);
        return await RunInOperationAsync(async cancellationToken =>
        {
            await InitializeStorageAsync().ConfigureAwait(false);
            return await action(cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    public void RequestCancellation()
    {
        try
        {
            _cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        catch (AggregateException exception)
        {
            Diagnostic(exception, "A job cancellation callback failed.");
        }
    }

    public async Task<TResult> RunInOperationAsync<TResult>(Func<CancellationToken, Task<TResult>> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_gate)
        {
            EnsureMutable();
            if (Run is null)
            {
                throw new InvalidOperationException("Begin the execution before starting its operation scope.");
            }

            if (_operationStarted)
            {
                throw new InvalidOperationException("Only one operation scope can run for each execution.");
            }

            _operationStarted = true;
        }

        // Start, invoke the delegate, and stop in this async flow. Starting an Activity inside
        // BeginAsync would not propagate its ambient context back to the caller after awaiting it.
        var scopes = new List<IJobOperationScope>();
        Exception? failure = null;
        try
        {
            foreach (var provider in _operationProviders)
            {
                try
                {
                    scopes.Add(provider.StartOperation(Run) ?? throw new InvalidOperationException("The operation provider returned no scope."));
                }
                catch (Exception exception)
                {
                    Diagnostic(exception, $"Could not start job operation provider '{provider.GetType().Name}'.");
                }
            }

            return await action(CancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception.GetBaseException();
            throw;
        }
        finally
        {
            var report = Run!;
            if (report.Outcome == JobRunOutcome.Running)
            {
                var outcome = failure is OperationCanceledException && CancellationToken.IsCancellationRequested ? JobRunOutcome.Cancelled : failure is not null ? JobRunOutcome.Failed : JobRunOutcome.Interrupted;
                report = report with
                {
                    Outcome = outcome,
                    CompletedAt = _time.GetUtcNow()
                };
            }

            // Providers can nest ambient operations. Complete and dispose each in reverse order.
            for (var index = scopes.Count - 1; index >= 0; index--)
            {
                var scope = scopes[index];
                try
                {
                    scope.Complete(report, failure);
                }
                catch (Exception exception)
                {
                    Diagnostic(exception, "Could not complete a job operation scope.");
                }
                finally
                {
                    try
                    {
                        scope.Dispose();
                    }
                    catch (Exception exception)
                    {
                        Diagnostic(exception, "Could not dispose a job operation scope.");
                    }
                }
            }
        }
    }

    public string GetViewerUrl(string? storageName = null)
    {
        if (Run is null)
        {
            throw new InvalidOperationException("The execution has not started.");
        }

        if (_urls is null)
        {
            throw new InvalidOperationException("Register an IJobLogUrlProvider to generate viewer links.");
        }

        var name = storageName ?? _storage.FirstOrDefault(s => s.Writer is not null)?.Storage.Name ?? _storage[0].Storage.Name;
        return _urls.GetViewerUrl(Run.Id, name);
    }

    internal void Write(LogLevel level, string category, EventId eventId, string message, Exception? exception)
    {
        var scopes = new List<string>();
        Scopes.ForEachScope((state, values) =>
        {
            if (values.Count < 32)
            {
                values.Add(Truncate(state?.ToString() ?? string.Empty, 1024));
            }
        }, scopes);
        var captured = new JobLogEntry
        {
            Sequence = 0,
            // Retain the writer's local offset when another server or browser replays the entry.
            Timestamp = _time.GetLocalNow(),
            Level = level,
            Category = category,
            EventId = eventId.Id,
            EventName = eventId.Name,
            Message = Truncate(message, _options.MaxEntryCharacters),
            Exception = exception is null ? null : Truncate(exception.ToString(), _options.MaxEntryCharacters),
            Scopes = scopes
        };
        while (true)
        {
            lock (_gate)
            {
                if (!_accepting)
                {
                    return;
                }

                if (_queue.Writer.TryWrite(captured with
                {
                    Sequence = _sequence + 1
                }))
                {
                    _sequence++;
                    return;
                }
            }

            // Never hold the producer lock while waiting for space. Otherwise other blocked
            // producers can starve the thread pool and keep the asynchronous pump from draining.
            if (!_queue.Writer.WaitToWriteAsync().AsTask().GetAwaiter().GetResult())
            {
                return;
            }
        }
    }

    public Task<JobRun> CompleteAsync(JobRunOutcome outcome, string? fallbackSummary = null)
    {
        if (outcome == JobRunOutcome.Running)
        {
            throw new ArgumentOutOfRangeException(nameof(outcome));
        }

        lock (_gate)
        {
            if (Run is null)
            {
                throw new InvalidOperationException("The execution has not started.");
            }

            return _completion ??= Task.Run(() => CompleteCoreAsync(outcome, fallbackSummary));
        }
    }

    private async Task<JobRun> CompleteCoreAsync(JobRunOutcome outcome, string? fallbackSummary)
    {
        try
        {
            string summary;
            try
            {
                summary = _summaryTemplate is null ? fallbackSummary ?? "Execution complete." : SummaryTemplateRenderer.Render(_summaryTemplate, _statistics);
            }
            catch (Exception exception)
            {
                summary = $"{fallbackSummary ?? "Execution complete."} Summary rendering failed: {exception.Message}";
                Write(LogLevel.Error, Run!.JobType, default, "Could not render the execution summary.", exception);
                if (outcome == JobRunOutcome.Succeeded)
                {
                    outcome = JobRunOutcome.Failed;
                }
            }

            Write(LogLevel.Information, Run!.JobType, default, $"{outcome}: {summary}", null);
            lock (_gate)
            {
                _accepting = false;
                _finished = true;
                _queue.Writer.TryComplete();
                // Statistics are never serialized or retained in reports or provider writers.
                _statistics = null;
                _summaryTemplate = null;
            }

            if (_pump is not null)
            {
                await _pump.ConfigureAwait(false);
            }

            var now = _time.GetUtcNow();
            Run = Run with
            {
                Outcome = outcome,
                CompletedAt = now,
                LastUpdatedAt = now
            };
            Run = FinalReport(summary);
            await UpdateProvidersAsync(Run).ConfigureAwait(false);
            // If final metadata persistence fails, refresh successful providers with that failure too.
            var updated = FinalReport(summary);
            if (updated.Summary != Run.Summary)
            {
                Run = updated;
                await UpdateProvidersAsync(Run, onlyPreviouslySuccessful: true).ConfigureAwait(false);
            }

            Run = FinalReport(summary);
            return Run;
        }
        finally
        {
            lock (_gate)
            {
                _statistics = null;
                _summaryTemplate = null;
                _finished = true;
                _accepting = false;
            }

            foreach (var state in _storage)
            {
                if (state.Writer is null)
                {
                    continue;
                }

                try
                {
                    await state.Writer.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    Diagnostic(exception, $"Could not dispose storage writer '{state.Storage.Name}'.");
                }
            }
        }
    }

    private JobRun FinalReport(string summary)
    {
        var results = Results();
        var storageSummary = string.Join("; ", results.Select(s => s.Succeeded ? $"{s.Name}: saved {s.EntriesWritten} entries" : $"{s.Name}: FAILED, {s.EntriesWritten} confirmed entries ({s.Error ?? "writer unavailable"})"));
        return Run! with
        {
            StorageResults = results,
            Summary = $"{Run!.Outcome}: {summary}\nExecution: {Run.Id}\nLog storage: {storageSummary}"
        };
    }

    private async Task PumpAsync()
    {
        using var timer = new PeriodicTimer(_options.FlushInterval, _time);
        var nextHeartbeat = _time.GetUtcNow() + _options.HeartbeatInterval;
        var batch = new List<JobLogEntry>(_options.BatchSize);
        while (await timer.WaitForNextTickAsync().ConfigureAwait(false))
        {
            while (_queue.Reader.TryRead(out var entry))
            {
                batch.Add(entry);
                if (batch.Count >= _options.BatchSize)
                {
                    await WriteBatchAsync(batch).ConfigureAwait(false);
                    batch.Clear();
                }

                if (_time.GetUtcNow() >= nextHeartbeat)
                {
                    await HeartbeatAsync().ConfigureAwait(false);
                    nextHeartbeat = _time.GetUtcNow() + _options.HeartbeatInterval;
                }
            }

            if (batch.Count > 0)
            {
                await WriteBatchAsync(batch).ConfigureAwait(false);
                batch.Clear();
            }

            if (_queue.Reader.Completion.IsCompleted)
            {
                break;
            }

            if (_time.GetUtcNow() >= nextHeartbeat)
            {
                await HeartbeatAsync().ConfigureAwait(false);
                nextHeartbeat = _time.GetUtcNow() + _options.HeartbeatInterval;
            }
        }
    }

    private Task WriteBatchAsync(IReadOnlyList<JobLogEntry> batch)
    {
        return Task.WhenAll(_storage.Select(s => s.Writer is null ? Task.CompletedTask : AttemptAsync(s, async token =>
        {
            await s.Writer.WriteAsync(batch, token).ConfigureAwait(false);
            s.EntriesWritten += batch.Count;
        })));
    }

    private async Task HeartbeatAsync()
    {
        var snapshot = Run! with
        {
            LastUpdatedAt = _time.GetUtcNow(),
            StorageResults = Results()
        };
        await UpdateProvidersAsync(snapshot).ConfigureAwait(false);
    }

    private Task UpdateProvidersAsync(JobRun run, bool onlyPreviouslySuccessful = false)
    {
        return Task.WhenAll(_storage.Select(s => s.Writer is null || (onlyPreviouslySuccessful && !s.LastUpdateSucceeded) ? Task.CompletedTask : AttemptAsync(s, async token =>
        {
            s.LastUpdateSucceeded = false;
            await s.Writer.UpdateRunAsync(run, token).ConfigureAwait(false);
            s.LastUpdateSucceeded = true;
        })));
    }

    private async Task AttemptAsync(StorageState state, Func<CancellationToken, Task> action)
    {
        // Storage finalization must continue even when the job's own token is cancelled.
        using var timeout = new CancellationTokenSource(_options.StorageOperationTimeout, _time);
        try
        {
            await action(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            state.Error = Truncate($"{exception.GetType().Name}: {exception.Message}", 1024);
            Diagnostic(exception, $"Job log storage '{state.Storage.Name}' failed.");
        }
    }

    private JobStorageResult[] Results()
    {
        return _storage.Select(s => s.Snapshot()).ToArray();
    }

    private void Diagnostic(Exception exception, string message)
    {
        try
        {
            _diagnostics.LogError(exception, "{Message}", message);
        }
        catch
        { /* A diagnostic provider must not terminate the storage pump. */
        }
    }

    private void EnsureMutable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finished)
        {
            throw new InvalidOperationException("The execution is already complete; create a new service scope.");
        }
    }

    private static string Truncate(string value, int length)
    {
        return value.Length <= length ? value : value[..length] + " [truncated]";
    }

    public void Dispose()
    {
        DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        RequestCancellation();
        try
        {
            if (Run is not null)
            {
                await CompleteAsync(JobRunOutcome.Interrupted, "Execution scope disposed before completion.").ConfigureAwait(false);
            }
        }
        finally
        {
            _statistics = null;
            _summaryTemplate = null;
            _cancellation.Dispose();
        }
    }
}
