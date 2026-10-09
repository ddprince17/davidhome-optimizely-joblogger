using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;

namespace DavidHome.Optimizely.JobLogger.Storage.AzureBlob;

internal sealed class AzureBlobJobLogWriter(AppendBlobClient log, BlobClient metadata) : IJobLogWriter
{
    private const int MaxAppendSize = 4 * 1024 * 1024;
    private long _position;
    public async Task WriteAsync(IReadOnlyList<JobLogEntry> entries, CancellationToken cancellationToken = default)
    {
        using var batch = new MemoryStream();
        foreach (var entry in entries)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, JobLogJson.Options);
            if (bytes.Length + 1 > MaxAppendSize)
            {
                throw new InvalidDataException("A single log entry exceeds the Azure append block size.");
            }

            if (batch.Length + bytes.Length + 1 > MaxAppendSize)
            {
                await AppendAsync(batch.ToArray(), cancellationToken).ConfigureAwait(false);
                batch.SetLength(0);
                batch.Position = 0;
            }

            batch.Write(bytes);
            batch.WriteByte((byte)'\n');
        }

        if (batch.Length > 0)
        {
            await AppendAsync(batch.ToArray(), cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task AppendAsync(byte[] bytes, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream(bytes, writable: false);
        try
        {
            await log.AppendBlockAsync(content, new AppendBlobAppendBlockOptions { Conditions = new AppendBlobRequestConditions { IfAppendPositionEqual = _position } }, cancellationToken).ConfigureAwait(false);
        }
        catch (RequestFailedException exception) when (exception.Status == 412 && exception.ErrorCode == "AppendPositionConditionNotMet")
        {
            // A network retry can receive 412 after the original append already succeeded.
            // Compare the committed range before accepting the replay, avoiding duplicate logs.
            var properties = await log.GetPropertiesAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            if (properties.Value.ContentLength < _position + bytes.Length)
            {
                throw;
            }

            using var existing = (await log.DownloadStreamingAsync(new BlobDownloadOptions { Range = new HttpRange(_position, bytes.Length) }, cancellationToken).ConfigureAwait(false)).Value;
            using var received = new MemoryStream();
            await existing.Content.CopyToAsync(received, cancellationToken).ConfigureAwait(false);
            if (!received.ToArray().AsSpan().SequenceEqual(bytes))
            {
                throw;
            }
        }

        _position += bytes.Length;
    }

    public async Task UpdateRunAsync(JobRun run, CancellationToken cancellationToken = default)
    {
        await metadata.UploadAsync(BinaryData.FromObjectAsJson(run, JobLogJson.Options), new BlobUploadOptions { HttpHeaders = new BlobHttpHeaders { ContentType = "application/json; charset=utf-8" } }, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }
}
