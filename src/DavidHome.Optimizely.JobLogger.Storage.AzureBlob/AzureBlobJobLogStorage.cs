using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;

namespace DavidHome.Optimizely.JobLogger.Storage.AzureBlob;

public sealed class AzureBlobJobLogStorage : IJobLogStorage
{
    private const int ReadRangeSize = 1024 * 1024;
    private readonly BlobContainerClient _container;
    private readonly AzureBlobJobLogOptions _options;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _initialization = new(1, 1);
    private bool _initialized;
    public AzureBlobJobLogStorage(string name, BlobServiceClient client, AzureBlobJobLogOptions options, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        if (options.PollInterval <= TimeSpan.Zero || options.StaleRunTimeout <= options.PollInterval)
        {
            throw new ArgumentException("The poll interval must be positive and the stale-run timeout must exceed it.", nameof(options));
        }

        Name = name;
        _container = client.GetBlobContainerClient(options.ContainerName);
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public string Name
    {
        get;
    }

    public async Task<IJobLogWriter> CreateWriterAsync(JobRun run, CancellationToken cancellationToken = default)
    {
        await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
        var log = _container.GetAppendBlobClient(LogPath(run.Id));
        // A fresh GUID and CreateAsync enforce one writer per run. Never overwrite existing logs.
        await log.CreateAsync(new AppendBlobCreateOptions { Conditions = new AppendBlobRequestConditions { IfNoneMatch = ETag.All }, HttpHeaders = new BlobHttpHeaders { ContentType = "application/x-ndjson; charset=utf-8" } }, cancellationToken).ConfigureAwait(false);
        var writer = new AzureBlobJobLogWriter(log, _container.GetBlobClient(RunPath(run.Id)));
        await writer.UpdateRunAsync(run, cancellationToken).ConfigureAwait(false);
        return writer;
    }

    public async Task<JobRun?> GetRunAsync(Guid runId, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _container.GetBlobClient(RunPath(runId)).DownloadContentAsync(cancellationToken).ConfigureAwait(false);
            return response.Value.Content.ToObjectFromJson<JobRun>(JobLogJson.Options);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
            return null;
        }
    }

    public async Task<JobRunPage> ListRunsAsync(int pageSize = 50, string? continuationToken = null, CancellationToken cancellationToken = default)
    {
        if (pageSize is < 1 or > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        await EnsureContainerAsync(cancellationToken).ConfigureAwait(false);
        await foreach (var page in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, "runs/", cancellationToken).AsPages(continuationToken, pageSize).WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            var records = await Task.WhenAll(page.Values.Select(async item =>
            {
                try
                {
                    var response = await _container.GetBlobClient(item.Name).DownloadContentAsync(cancellationToken).ConfigureAwait(false);
                    return response.Value.Content.ToObjectFromJson<JobRun>(JobLogJson.Options);
                }
                catch (RequestFailedException exception) when (exception.Status == 404)
                {
                    return null;
                }
            })).ConfigureAwait(false);
            return new JobRunPage(records.OfType<JobRun>().Select(DetectInterrupted).ToArray(), page.ContinuationToken);
        }

        return new JobRunPage([]);
    }

    public async IAsyncEnumerable<JobLogStreamEvent> ReadAsync(Guid runId, long position = 0, bool follow = true, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (position < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(position));
        }

        var run = await GetRunAsync(runId, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException($"Execution '{runId}' does not exist in '{Name}'.");
        var blob = _container.GetAppendBlobClient(LogPath(runId));
        var readOffset = position;
        using var pending = new MemoryStream();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var properties = await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            var length = properties.Value.ContentLength;
            if (readOffset > length)
            {
                throw new ArgumentOutOfRangeException(nameof(position), "The cursor exceeds the log length.");
            }

            while (readOffset < length)
            {
                var count = Math.Min(ReadRangeSize, length - readOffset);
                using var response = (await blob.DownloadStreamingAsync(new BlobDownloadOptions { Range = new HttpRange(readOffset, count) }, cancellationToken).ConfigureAwait(false)).Value;
                pending.Position = pending.Length;
                await response.Content.CopyToAsync(pending, cancellationToken).ConfigureAwait(false);
                readOffset += count;
                var bytes = pending.GetBuffer();
                var total = checked((int)pending.Length);
                var start = 0;
                while (start < total)
                {
                    var newline = Array.IndexOf(bytes, (byte)'\n', start, total - start);
                    if (newline < 0)
                    {
                        break;
                    }

                    var entry = JsonSerializer.Deserialize<JobLogEntry>(bytes.AsSpan(start, newline - start), JobLogJson.Options) ?? throw new InvalidDataException("The log contains an empty entry.");
                    position += newline - start + 1;
                    start = newline + 1;
                    yield return new JobLogStreamEvent(position, Entry: entry);
                }

                var remaining = total - start;
                if (remaining > 4 * 1024 * 1024)
                {
                    throw new InvalidDataException("The log contains an oversized entry.");
                }

                Buffer.BlockCopy(bytes, start, bytes, 0, remaining);
                pending.SetLength(remaining);
                pending.Position = remaining;
            }

            run = await GetRunAsync(runId, cancellationToken).ConfigureAwait(false) ?? run;
            run = DetectInterrupted(run);
            if (run.Outcome != JobRunOutcome.Running)
            {
                // Completion metadata is committed after the final append. Recheck the length so
                // completion racing our earlier range snapshot cannot hide the last log batch.
                var finalProperties = await blob.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
                if (readOffset < finalProperties.Value.ContentLength)
                {
                    continue;
                }

                if (pending.Length != 0)
                {
                    throw new InvalidDataException("The completed log ends with an incomplete entry.");
                }

                yield return new JobLogStreamEvent(position, Run: run);
                yield break;
            }

            // These events also keep the SSE connection alive when a running job produces no logs.
            yield return new JobLogStreamEvent(position, Run: run);
            if (!follow)
            {
                yield break;
            }

            await Task.Delay(_options.PollInterval, _time, cancellationToken).ConfigureAwait(false);
        }
    }

    private JobRun DetectInterrupted(JobRun run)
    {
        return run.Outcome == JobRunOutcome.Running && _time.GetUtcNow() - run.LastUpdatedAt > _options.StaleRunTimeout ? run with
        {
            Outcome = JobRunOutcome.Interrupted,
            Summary = "Execution heartbeat expired. The application may have stopped or lost access to this storage provider."
        }

        : run;
    }

    private async Task EnsureContainerAsync(CancellationToken cancellationToken)
    {
        if (_initialized)
        {
            return;
        }

        await _initialization.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            await _container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _initialization.Release();
        }
    }

    internal static string LogPath(Guid id)
    {
        return $"logs/{id:N}.ndjson";
    }

    // Version-7 GUIDs sort by creation time. Complementing each hex digit puts newest first
    // in Azure's lexicographic listing without loading the entire execution history.
    internal static string RunPath(Guid id)
    {
        const string hex = "0123456789abcdef";
        var key = new string(id.ToString("N").Select(c => hex[15 - hex.IndexOf(c)]).ToArray());
        return $"runs/{key}.json";
    }
}
