using System.Net;
using Azure.Core.Pipeline;
using Azure.Storage;
using Azure.Storage.Blobs;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using DavidHome.Optimizely.JobLogger.Storage.AzureBlob;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
[TestCategory("AzureBlob")]
public sealed class AzureBlobStorageTests
{
    // Public Azurite development credential, never used for production storage.
    private const string DevelopmentKey = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";
    private BlobServiceClient _client = null!;
    private string _container = null!;
    [TestInitialize]
    public void Initialize()
    {
        var port = Environment.GetEnvironmentVariable("JOBLOGGER_AZURITE_BLOB_PORT");
        if (string.IsNullOrWhiteSpace(port))
        {
            Assert.Inconclusive("Set JOBLOGGER_AZURITE_BLOB_PORT to enable Azure Blob integration tests.");
        }

        _client = Client(int.Parse(port!));
        _container = "joblogger-test-" + Guid.NewGuid().ToString("N");
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        if (_client is not null)
        {
            await _client.GetBlobContainerClient(_container).DeleteIfExistsAsync();
        }
    }

    private static BlobServiceClient Client(int port, BlobClientOptions? options = null)
    {
        return new(new Uri($"http://127.0.0.1:{port}/devstoreaccount1"), new StorageSharedKeyCredential("devstoreaccount1", DevelopmentKey), options);
    }

    private AzureBlobJobLogStorage Storage(string name, TimeProvider? time = null, BlobServiceClient? client = null)
    {
        return new(name, client ?? _client, new AzureBlobJobLogOptions { ContainerName = _container, PollInterval = TimeSpan.FromMilliseconds(20), StaleRunTimeout = TimeSpan.FromSeconds(10) }, time);
    }

    private static JobRun Run(DateTimeOffset? started = null, Guid? id = null)
    {
        var now = started ?? DateTimeOffset.UtcNow;
        return new JobRun
        {
            Id = id ?? Guid.NewGuid(),
            JobType = "ImportJob",
            DisplayName = "Import",
            StartedAt = now,
            LastUpdatedAt = now
        };
    }

    private static JobLogEntry Entry(long sequence, string message)
    {
        return new()
        {
            Sequence = sequence,
            Timestamp = DateTimeOffset.UtcNow,
            Level = LogLevel.Information,
            Category = "ImportJob",
            Message = message
        };
    }

    [TestMethod]
    public async Task IndependentReadersSeeLiveAppendsAndReopenCompletedRuns()
    {
        var run = Run();
        await using var writer = await Storage("writer").CreateWriterAsync(run);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var reader = Storage("another-instance").ReadAsync(run.Id, cancellationToken: timeout.Token).GetAsyncEnumerator();
        Assert.IsTrue(await reader.MoveNextAsync());
        Assert.AreEqual(JobRunOutcome.Running, reader.Current.Run!.Outcome);
        await writer.WriteAsync([Entry(1, "first 🚀\nnext line")]);
        var first = await NextEntry(reader);
        Assert.AreEqual("first 🚀\nnext line", first.Entry!.Message);
        var pendingRead = NextEntry(reader);
        await writer.WriteAsync([Entry(2, "second")]);
        var second = await pendingRead;
        Assert.IsTrue(second.Position > first.Position);
        var completed = run with
        {
            Outcome = JobRunOutcome.Succeeded,
            CompletedAt = DateTimeOffset.UtcNow,
            Summary = "Imported two records."
        };
        await writer.UpdateRunAsync(completed);
        while (await reader.MoveNextAsync())
        {
            if (reader.Current.Run?.Outcome == JobRunOutcome.Succeeded)
            {
                break;
            }
        }

        Assert.AreEqual(JobRunOutcome.Succeeded, reader.Current.Run!.Outcome);
        // New provider/client objects simulate a viewer reconnecting after an application restart.
        var reopened = Storage("restarted");
        Assert.AreEqual(completed.Summary, (await reopened.GetRunAsync(run.Id))!.Summary);
        var resumed = await ReadAll(reopened, run.Id, first.Position);
        Assert.AreEqual(1, resumed.Count(e => e.Entry is not null));
        Assert.AreEqual("second", resumed.Single(e => e.Entry is not null).Entry!.Message);
        Assert.AreEqual(completed.Summary, resumed.Last().Run!.Summary);
    }

    [TestMethod]
    public async Task RecordsSplitAcrossDownloadRangesRemainCompleteAndOrdered()
    {
        var run = Run();
        var storage = Storage("ranges");
        await using var writer = await storage.CreateWriterAsync(run);
        var first = new string('a', 700_000) + " Montréal 🚀";
        var second = new string('b', 700_000) + " 東京";
        await writer.WriteAsync([Entry(1, first), Entry(2, second)]);
        await writer.UpdateRunAsync(run with
        {
            Outcome = JobRunOutcome.Succeeded,
            CompletedAt = DateTimeOffset.UtcNow
        });
        var entries = (await ReadAll(storage, run.Id)).Where(e => e.Entry is not null).Select(e => e.Entry!).ToArray();
        Assert.AreEqual(2, entries.Length);
        Assert.AreEqual(first, entries[0].Message);
        Assert.AreEqual(second, entries[1].Message);
    }

    [TestMethod]
    public async Task ListingUsesDurableNewestFirstPagination()
    {
        var storage = Storage("history");
        var old = Run(DateTimeOffset.FromUnixTimeMilliseconds(0), Guid.Parse("00000000-0000-7fff-bfff-ffffffffffff"));
        var latest = Run(DateTimeOffset.FromUnixTimeMilliseconds(1), Guid.Parse("00000000-0001-7000-8000-000000000000"));
        await using var oldWriter = await storage.CreateWriterAsync(old);
        await using var latestWriter = await storage.CreateWriterAsync(latest);
        var first = await storage.ListRunsAsync(1);
        Assert.AreEqual(latest.Id, first.Items.Single().Id);
        Assert.IsNotNull(first.ContinuationToken);
        var second = await storage.ListRunsAsync(1, first.ContinuationToken);
        Assert.AreEqual(old.Id, second.Items.Single().Id);
    }

    [TestMethod]
    public async Task MissingHeartbeatTerminatesStreamingAsInterrupted()
    {
        var run = Run();
        await using var writer = await Storage("writer").CreateWriterAsync(run);
        var future = new FixedTimeProvider(DateTimeOffset.UtcNow.AddMinutes(5));
        var events = await ReadAll(Storage("reader", future), run.Id);
        Assert.AreEqual(JobRunOutcome.Interrupted, events.Last().Run!.Outcome);
    }

    [TestMethod]
    public async Task LostAppendResponseDoesNotDuplicateTheCommittedBatch()
    {
        using var handler = new LostAppendResponseHandler();
        using var http = new HttpClient(handler);
        var options = new BlobClientOptions
        {
            Transport = new HttpClientTransport(http)
        };
        options.Retry.MaxRetries = 1;
        options.Retry.Delay = TimeSpan.FromMilliseconds(1);
        options.Retry.MaxDelay = TimeSpan.FromMilliseconds(10);
        var port = int.Parse(Environment.GetEnvironmentVariable("JOBLOGGER_AZURITE_BLOB_PORT")!);
        var storage = Storage("retry", client: Client(port, options));
        var run = Run();
        await using var writer = await storage.CreateWriterAsync(run);
        await writer.WriteAsync([Entry(1, "only once")]);
        await writer.UpdateRunAsync(run with
        {
            Outcome = JobRunOutcome.Succeeded,
            CompletedAt = DateTimeOffset.UtcNow
        });
        Assert.IsTrue(handler.ResponseLost);
        var entries = (await ReadAll(storage, run.Id)).Where(e => e.Entry is not null).ToArray();
        Assert.AreEqual(1, entries.Length);
        Assert.AreEqual("only once", entries[0].Entry!.Message);
    }

    private static async Task<JobLogStreamEvent> NextEntry(IAsyncEnumerator<JobLogStreamEvent> reader)
    {
        while (await reader.MoveNextAsync())
        {
            if (reader.Current.Entry is not null)
            {
                return reader.Current;
            }
        }

        throw new InvalidOperationException("The stream completed without another entry.");
    }

    private static async Task<List<JobLogStreamEvent>> ReadAll(IJobLogStorage storage, Guid id, long position = 0)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var events = new List<JobLogStreamEvent>();
        await foreach (var item in storage.ReadAsync(id, position, follow: false, cancellationToken: timeout.Token))
        {
            events.Add(item);
        }

        return events;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }
    }

    private sealed class LostAppendResponseHandler : DelegatingHandler
    {
        private int _lost;
        public bool ResponseLost
        {
            get
            {
                return _lost != 0;
            }
        }

        public LostAppendResponseHandler() : base(new HttpClientHandler())
        {
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Created && request.RequestUri!.Query.Contains("comp=appendblock", StringComparison.Ordinal) && Interlocked.Exchange(ref _lost, 1) == 0)
            {
                response.Dispose();
                throw new HttpRequestException("The committed append's response was lost.");
            }

            return response;
        }
    }
}
