# DavidHome Optimizely JobLogger

Scheduled job reports for **Optimizely CMS 12 and 13**. A scoped `IJobLogger<TJob>` captures an ordered execution history, forwards ordinary logging calls to Microsoft `ILogger<TJob>`, and writes batches to every registered storage provider. The CMS backoffice includes a read-only Monaco viewer for live and completed executions.

## Install and register

Install the package for the site's **CMS major version**. A CMS 12 site targeting .NET 10 still uses the CMS 12 package.

| Site | Install | CMS dependency range |
| --- | --- | --- |
| CMS 12 on .NET 8 or .NET 10 | `dotnet add package DavidHome.Optimizely.JobLogger.CMS12 --version 0.1.0-beta.30` | CMS MVC 12.23.2+ and UI Core 12.17.0+, both below 13 |
| CMS 13 on .NET 10 | `dotnet add package DavidHome.Optimizely.JobLogger.CMS13 --version 0.1.0-beta.30` | CMS MVC and UI Core 13.x |

Both adapters provide the same assembly, namespaces, scheduled job base, Azure provider dependency and protected viewer. Each release uses one version for the two adapters and the five shared packages. Choose one adapter per application.

**Upgrading from beta.29.** Update all JobLogger references to the same version. Core forwards the public contracts and models to their new assemblies. Namespaces stay the same. A class library that only uses the logger interfaces can replace its Core reference with Contracts.

**Upgrading from beta.28 or earlier.** Rebuild your jobs and services with the updated packages. Replace the non-generic `ReportScheduledJobBase` with `ReportScheduledJobBase<MyJob>` and inject `IJobLogger<MyJob>`, using the concrete job class for both type arguments. Keep the same type in helpers because `IJobLogger<TJob>` is now invariant. Code that previously injected `IJobExecution` or `JobExecutionContext` directly should use the typed logger's `Execution` property.

**Upgrading a CMS 13 site from beta.24 or beta.25.** Run `dotnet remove package DavidHome.Optimizely.JobLogger` in the CMS web project, then run the CMS 13 install command above. If you use Central Package Management, update the package ID in `Directory.Packages.props` as well. Align any direct JobLogger package references to the same version. Run `dotnet restore` and commit the refreshed `packages.lock.json` if your project uses locked restore. Service registration and viewer permissions stay the same.

For another release, use its exact version in the install command. A branch named `release/0.1.0` publishes numbered versions of the form `0.1.0-beta.N`. The default branch publishes stable versions. Other branches publish commit-specific prereleases such as `0.1.0-ci.4.g0123456789ab`.

For a local build, add the package directory to the site's NuGet configuration with `dotnet nuget add source /path/to/packages --name JobLoggerLocal --configfile nuget.config`. Keep the Optimizely and NuGet.org sources for dependencies. If the site uses package source mapping, map `DavidHome.Optimizely.JobLogger*` to `JobLoggerLocal`. Install the adapter with `--version` set to the version in that feed.

| Package | Purpose |
| --- | --- |
| `DavidHome.Optimizely.JobLogger.Models` | Execution snapshots, outcomes, storage results, log entries and stream events |
| `DavidHome.Optimizely.JobLogger.Contracts` | Typed logger, execution, storage, viewer link and telemetry interfaces. Includes Models. |
| `DavidHome.Optimizely.JobLogger.Core` | Runtime logging, execution scopes, templates and service registration |
| `DavidHome.Optimizely.JobLogger.Storage.AzureBlob` | Azure append blob persistence and cross-instance streaming |
| `DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights` | Optional Application Insights operation scopes using the application's existing telemetry client |

Register JobLogger after CMS services. Add at least one storage provider so the viewer can read the logs.

```csharp
services.AddDavidHomeJobLogger(configuration)
    .AddAzureBlobStorage();
```

Every library option is optional and has a default. No options delegate is required. All settings live under **`DavidHome:JobLogger`**. The parameterless `AddDavidHomeJobLogger()` and `AddJobLoggerCore()` overloads read the application's `IConfiguration` from DI when available; explicitly passing the root configuration also works. Optional delegates override the JSON values.

The default Azure client connects to the local Azurite emulator. Configure a production connection string or service URI in `appsettings.json` or another configuration provider. This complete example shows the defaults; individual properties, sections, or the entire `DavidHome` node can be omitted:

```json
{
  "DavidHome": {
    "JobLogger": {
      "MinimumLevel": "Information",
      "QueueCapacity": 10000,
      "BatchSize": 128,
      "MaxEntryCharacters": 32768,
      "FlushInterval": "00:00:01",
      "HeartbeatInterval": "00:00:15",
      "StorageOperationTimeout": "00:00:30",
      "AzureBlob": {
        "ConnectionString": "UseDevelopmentStorage=true",
        "ContainerName": "dhjoblogs",
        "PollInterval": "00:00:01",
        "StaleRunTimeout": "00:02:00"
      },
      "ApplicationInsights": {
        "Enabled": true,
        "OperationNamePrefix": "Scheduled job: ",
        "TrackExceptions": true
      }
    }
  }
}
```

For production, configure `ServiceUri` to use the Azure SDK's default credential chain, including managed identity. `ServiceUri` defaults to null and takes precedence over `ConnectionString` when present. For example, the environment variable `DavidHome__JobLogger__AzureBlob__ServiceUri` sets that value. The client is registered through `Microsoft.Extensions.Azure`, following VirtualText's named-client pattern. A `BlobServiceClient` overload supports custom credentials and SDK options while still binding the other provider options from JSON:

```csharp
services.AddDavidHomeJobLogger()
    .AddAzureBlobStorage(blobServiceClient);
```

The container is created privately on first use. The configured identity needs permission to create the container and read/write its blobs. All application instances must use the same provider names and backing storage. Keep the application's existing CMS endpoint mapping (`MapContent` and/or its controller mapping).

Grant the **JobLogger / ViewLogs** permission to the CMS roles that should view reports. The **Job logs** menu and the viewer, listing, streaming, and download endpoints enforce that permission and authentication. No Azure credentials or public blob URLs are sent to the browser. Both packages deploy the module to `modules/_protected/DavidHome.Optimizely.JobLogger/DavidHome.Optimizely.JobLogger.zip` in the site content root, build output and publish directory. A source project reference supplies the same relative path in its build and publish output. When running a project-reference site from source, use the output as its content root or copy the zip into its content root.

## Implement a scheduled job

Inject `IJobLogger<TJob>` and implement `ExecuteJobAsync`. This CMS 13 job uses the default summary. On CMS 12 replace the attribute alias with `using ScheduledJobAttribute = EPiServer.PlugIn.ScheduledPlugInAttribute;`.

```csharp
using DavidHome.Optimizely.JobLogger;
using DavidHome.Optimizely.JobLogger.Contracts;
using Microsoft.Extensions.Logging;
using ScheduledJobAttribute = EPiServer.Scheduler.ScheduledJobAttribute;

[ScheduledJob(DisplayName = "Inventory check", GUID = "389f6e8f-8c29-439f-8396-f3834b2cf83d")]
public sealed class InventoryCheck(IJobLogger<InventoryCheck> logger)
    : ReportScheduledJobBase<InventoryCheck>(logger)
{
    protected override async Task ExecuteJobAsync(CancellationToken cancellationToken)
    {
        Logger.LogInformation("Checking inventory");
        await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
        Logger.LogWarning("Low stock for {Product}", "Alloy Plan");
    }
}
```

Replace the delay with the job's I/O. Pass the token to each operation, check it in long-running loops and await all child tasks. **Stop** and host shutdown signal the token. The base class waits for the job to finish, then flushes pending logs even after cancellation.

### Follow an execution

1. Start the job in Optimizely **Scheduled Jobs**. Under **Status**, choose **View live job logs**. The base class calls `OnStatusChanged` once per execution. Both CMS versions display the current status as text, so the packaged admin script turns the JobLogger path into a link. It opens the protected viewer in a new tab.
2. Read the logs in read-only Monaco. New entries stream automatically. Clear **Follow output** to stop scrolling while messages keep arriving. The level filter changes only the display. **Download logs** includes the full stored log.
3. In **History**, open **View logs** for the desired storage provider. Alternatively, open **Add-ons → Job logs** and select a provider and execution. Use **Load more** to browse older runs.

Entries start with the job host's local timestamp and UTC offset (equivalent to `DateTimeOffset.Now`), followed by the level. Playback and downloads retain the original offset, even on a different server. Run metadata and heartbeat times use UTC.

```text
2026-12-29T21:34:00.1234567-05:00 [Warning] InventoryCheck Low stock for Alloy Plan
```

The default summary shows the outcome, execution ID, confirmed entry count per provider, and links to the saved copies. Failed work is logged and reported to CMS through `JobExecutionException` so the History row is marked **Failed** and includes the summary. Cancellation produces a **Cancelled** report.

When handling `JobExecutionException` in code, use `OriginalException` to inspect the failure or `GetBaseException()` for its root cause. Starting with beta.28, `InnerException` stays empty because CMS appends its message as unencoded HTML. The original exception is still logged and available to telemetry.

A storage failure is reported separately and does not change the business outcome. If the first provider fails to initialize, the live link uses the first available provider. History offers links only for providers that saved output.

### Libraries without CMS dependencies

For a library that logs work on behalf of a scheduled job, install Contracts. A library reading reports can install Models alone. Both support plain .NET 8 and .NET 10. Neither requires ASP.NET Core, the JobLogger runtime, a storage SDK or an Optimizely package.

```bash
dotnet add package DavidHome.Optimizely.JobLogger.Contracts --version 0.1.0-beta.30
```

```bash
dotnet add package DavidHome.Optimizely.JobLogger.Models --version 0.1.0-beta.30
```

Keep the concrete job and `ReportScheduledJobBase<TJob>` in the CMS-specific adapter. The host supplies the implementation through `AddDavidHomeJobLogger` or `AddJobLoggerCore`. An ordinary `ILogger<TService>` writes to the application's logging pipeline. To include a service's messages in the report, pass the job's logger into the operation or inject `IJobLogger<TJob>` using the job's type, as below.

### Reusable services

To share a report with a service, register the service as an open generic and inject `IProductImportService<ProductImportJob>` into the job. The scoped logger uses the same job type throughout.

```csharp
services.AddScoped(typeof(IProductImportService<>), typeof(ProductImportService<>));
```

```csharp
public interface IProductImportService<TJob>
{
    Task<int> ImportAsync(CancellationToken cancellationToken);
}

public sealed class ProductImportService<TJob>(IJobLogger<TJob> logger)
    : IProductImportService<TJob>
{
    public async Task<int> ImportAsync(CancellationToken cancellationToken)
    {
        using var scope = logger.BeginScope("Product import");
        logger.LogInformation("Importing products");
        // Your asynchronous work, using cancellationToken.
        await Task.Delay(10, cancellationToken);
        return 1;
    }
}
```

Another job injects `IProductImportService<AnotherJob>`. In a single DI scope, all consumers of `IJobLogger<ProductImportJob>` share the import's report, statistics, and cancellation token. `IJobLogger<AnotherJob>` has its own execution, even if both jobs run concurrently in that scope. The logger requires the exact job type.

When invoking jobs outside CMS, create a fresh scope for every run, including concurrent runs of the same job type. Use scoped or transient services for work that consumes `IJobLogger<TJob>`. Ordinary `ILogger<T>` registrations remain untouched.

The complete, compiled example is in [samples/DavidHome.Optimizely.JobLogger.Examples](samples/DavidHome.Optimizely.JobLogger.Examples).

### Statistics and summaries

The default summary needs no configuration. To include your own counts, set a template on the scoped logger inside `ExecuteJobAsync`. The compiled product import sample uses the following pattern.

```csharp
var statistics = new ImportStatistics();
Logger.Statistics = statistics;
Logger.SummaryTemplate = "Imported {{Imported}} products.";
statistics.Imported = await importer.ImportAsync(cancellationToken);
```

Assign a fresh statistics object inside each execution. Services using the same scoped `IJobLogger<TJob>` can access it through `Statistics`. The logger releases it after summary rendering on success, cancellation, failure, or scope cleanup. The consumer controls synchronization if multiple tasks mutate it. Only the resulting summary text is persisted.

Supported placeholders include `{{Imported}}` and `{{Counts.Errors}}`. Public properties, public fields, string-keyed dictionaries, and `IReadOnlyDictionary<string, object?>` are supported. Values use `ToString()`. Missing or null values become empty text. Names are case-sensitive. Expressions and method calls are not evaluated. A throwing getter produces a failed report and still releases the object.

Every final summary identifies the outcome, execution ID, and **all** storage providers, with confirmed entry counts or failures. The summary log entry contains the rendered statistics; persisted run metadata contains the full storage report, which is displayed in the viewer's execution summary. Final metadata failures are included in the CMS result and copied to surviving providers when possible. A failed provider may contain a partial history or an older running record.

## Add storage providers

Implement `IJobLogStorage` and register it alongside Azure:

```csharp
services.AddDavidHomeJobLogger()
    .AddAzureBlobStorage()
    .AddStorage<MyArchiveStorage>();
```

A provider has a unique, stable `Name` and implements:

- `CreateWriterAsync`: create a writer for a fresh execution ID.
- `GetRunAsync` and `ListRunsAsync`: retrieve persisted reports and paged execution history.
- `ReadAsync`: yield ordered entries and run events, support a durable reconnect cursor, and optionally follow running executions across application instances.

Each `IJobLogWriter` belongs to one execution. `WriteAsync` must durably commit the entire ordered batch before returning. `UpdateRunAsync` persists periodic heartbeats and the final outcome/summary. Dispose releases resources; log durability must not depend on disposal. Providers must observe the supplied cancellation token, including operation timeouts. They are registered as singletons and must safely support independent executions concurrently. Writers are used sequentially for each run.

To register two Azure destinations, give them different names:

```csharp
services.AddDavidHomeJobLogger()
    .AddAzureBlobStorage(name: "Primary")
    .AddAzureBlobStorage(name: "Archive");
```

Their independent options are read from `DavidHome:JobLogger:AzureBlob:Primary` and `DavidHome:JobLogger:AzureBlob:Archive`. Each destination inherits the option class defaults when properties are omitted. All providers receive the same ordered entries. The viewer selects a provider rather than combining duplicated histories.

## Operation scopes and Application Insights

Install `DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights` when the application already uses Application Insights, then opt into its operation provider:

```csharp
services.AddDavidHomeJobLogger(configuration)
    .AddAzureBlobStorage()
    .AddApplicationInsightsOperations();
```

The provider reuses the `TelemetryClient` registered by your application's Application Insights SDK. It does not create another client, configure a second telemetry pipeline, or require another connection string. An execution creates a `RequestTelemetry` operation around storage initialization, job work, the log writer, and final report completion. It records duration, success, outcome, execution ID, job type, scheduled job ID, and each storage provider's success. Logs and dependencies emitted through the existing Application Insights pipeline inside that operation share its correlation context, including awaited work and child tasks.

Unhandled job exceptions are explicitly tracked by default. Set `DavidHome:JobLogger:ApplicationInsights:TrackExceptions` to false when your application's logging pipeline already tracks them, to avoid duplicate exception telemetry. `Enabled` defaults to true and `OperationNamePrefix` to `Scheduled job: `. Cancelled and interrupted runs have their own outcomes and are unsuccessful operations; expected cancellation is not tracked as an exception. Telemetry provider failures are logged through the normal logger and cannot override the job's business outcome.

The Contracts package defines `IJobOperationProvider` and `IJobOperationScope` without an Application Insights dependency. Register your own provider with `AddOperationProvider<MyOperationProvider>()`. Its synchronous `StartOperation(JobRun)` creates the ambient context and returns a scope. `Complete(JobRun, Exception?)` receives the final outcome and original unhandled exception; `Dispose()` closes the operation. Providers are scoped, started in registration order, and completed/disposed in reverse order. Start and stop occur in the same async flow, allowing an implementation based on OpenTelemetry's `ActivitySource` or another operation system. The scheduled-job base class handles this lifecycle automatically.

### Azure storage and streaming

Each execution has one append blob (`logs/<execution-id>.ndjson`) and a run metadata blob (`runs/<reverse-sort-key>.json`). Version-7 execution IDs allow paged listings with the newest executions first. Metadata contains the original execution ID. Logs survive application restarts.

A writer batches newline-delimited JSON records and uses append-position conditions. If an append succeeds but its response is lost, a retried append's position mismatch is reconciled by comparing the already committed bytes, avoiding duplicates. Writes use blocks of at most 4 MiB. An append blob permits 50,000 blocks; runs exceeding that service limit are reported as storage failures. There is no log rotation in this version.

The Azure reader polls blob properties and downloads only new byte ranges. It handles records spanning download ranges and resumes from a byte cursor. Azure permits reads while the writer appends; its download streams are finite snapshots, so the provider tails with repeated range requests. The browser receives server-sent events and reconnects using `Last-Event-ID`. No shared application memory or sticky sessions are required. Heartbeats keep quiet jobs alive; stale running records appear as interrupted without claiming that the consumer's arbitrary code was terminated.

Default latency is approximately one flush interval plus one polling interval. Reading does incur Azure transactions, but no per-message CMS database writes. Reverse proxies should allow long-lived SSE requests and avoid response buffering.

Retention defaults to indefinite storage. Configure Azure Storage lifecycle rules for **both** `logs/` append blobs and `runs/` block blobs to enforce your retention policy. Do not expire blobs belonging to active jobs. The browser keeps a limited recent window for responsiveness; downloads include the full persisted output. Unexpected process termination can lose entries still in the queue; the last persisted heartbeat lets viewers identify an interrupted execution.

## Configuration

| Core option | Default |
| --- | --- |
| `MinimumLevel` | `Information` |
| `QueueCapacity` | 10,000 entries |
| `BatchSize` | 128 entries |
| `MaxEntryCharacters` | 32,768 per message/exception |
| `FlushInterval` | 1 second |
| `HeartbeatInterval` | 15 seconds |
| `StorageOperationTimeout` | 30 seconds |

| Azure option (`DavidHome:JobLogger:AzureBlob`) | Default |
| --- | --- |
| `ConnectionString` | `UseDevelopmentStorage=true` |
| `ServiceUri` | null; uses the connection string |
| `ContainerName` | `dhjoblogs` |
| `PollInterval` | 1 second |
| `StaleRunTimeout` | 2 minutes |

| Application Insights option (`DavidHome:JobLogger:ApplicationInsights`) | Default |
| --- | --- |
| `Enabled` | true |
| `OperationNamePrefix` | `Scheduled job: ` |
| `TrackExceptions` | true |

The bounded queue applies backpressure when full rather than silently dropping entries. Messages and exception strings exceeding the configured character limit are marked as truncated. Up to 32 textual scopes are recorded. Microsoft logging providers receive the original state, formatter, exception, event ID, and scope; report filtering is independent of the application's Microsoft logger filters. Set `StaleRunTimeout` comfortably above heartbeat and storage operation intervals.

## Other background executions

Reference the Core package and create an explicit service scope for each execution. Resolve `IJobLogger<MyBackgroundTask>` and participating services from that scope. Pass the matching task type to `RunInOperationAsync` and call `CompleteAsync` inside the operation.

```csharp
await logger.Execution.RunInOperationAsync(typeof(MyBackgroundTask), async cancellationToken =>
{
    try
    {
        await worker.RunAsync(cancellationToken);
        return await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        return await logger.Execution.CompleteAsync(JobRunOutcome.Cancelled);
    }
    catch (Exception exception)
    {
        await logger.Execution.CompleteAsync(JobRunOutcome.Failed, exception.Message);
        throw;
    }
});
```

`logger.Execution.RequestCancellation()` signals that job's token. Disposing an unfinished scope records an interrupted report and releases statistics. Register `IJobLogUrlProvider` if your background work needs viewer links.

## Build and test

Use the .NET 10 SDK, the .NET 8 and .NET 10 ASP.NET Core runtimes, and Node.js/npm. Build the frontend once for both CMS adapters.

```bash
cd src/DavidHome.Optimizely.JobLogger/Frontend
npm ci
npm test
npm run build
cd ../../..
dotnet restore DavidHome.Optimizely.JobLogger.sln --locked-mode
dotnet build DavidHome.Optimizely.JobLogger.sln -c Release --no-restore
dotnet test DavidHome.Optimizely.JobLogger.sln -c Release --no-build --no-restore
dotnet pack DavidHome.Optimizely.JobLogger.sln -c Release --no-build --no-restore -o artifacts/packages
python3 tests/packaging/verify.py artifacts/packages --migrate-from 0.1.0-beta.25
```

The Python 3 package check expects one release in the specified directory. It verifies all seven manifests, compares the bundled Monaco files with the frontend build, runs plain .NET 8 and 10 consumers of Models and Contracts, and restores three fresh web projects. With `--migrate-from` it also upgrades a CMS 13 project that already deployed the unsuffixed beta from NuGet.org. Each web project builds, publishes and runs the compiled product import sample with the installed packages.

Azure integration tests are opt-in. Start Azurite's blob service on an unused port, then run:

```bash
JOBLOGGER_AZURITE_BLOB_PORT=10010 dotnet test DavidHome.Optimizely.JobLogger.sln -c Release --no-build --no-restore
```

Those tests create and remove uniquely named test containers on the local emulator. They exercise concurrent readers/writers, reconnect cursors, large records across range boundaries, durable pagination, interrupted runs, and lost append responses. Without the environment variable, Azure tests are skipped.

Run the deterministic viewer checks against the built Monaco assets with the browser versions locked in `tests/browser`.

```bash
npm ci --prefix tests/browser
npm --prefix tests/browser run install:browsers
npm --prefix tests/browser run smoke -- --browser chromium
npm --prefix tests/browser run smoke -- --browser firefox
```

Run `tests/Alloy/run.sh all` for the real CMS matrix. It publishes the official Alloy sites, starts SQL Server and Azurite, and exercises successful, cancelled and failed scheduled jobs, notifications, native status links, history, log streaming, downloads and permission decisions through the native UI in both browsers. The runner also accepts a previously packed local feed. [Alloy setup and commands](tests/Alloy/README.md)

## GitHub builds and releases

Pull requests and branch pushes run the frontend, native unit and Azure tests, both Alloy sites, package consumers, CodeQL and secret detection. The workflow retains the verified seven-package feed and TRX reports for seven days. Passing branch pushes publish those same files to NuGet.org. A passing default-branch push also creates a GitHub release at the tested commit using the repository changelog. Tag pushes do not start a workflow. [Release setup and retry rules](CONTRIBUTING.md#release-configuration)

## References

- [Optimizely CMS 12 scheduled jobs](https://docs.optimizely.com/cms-12/docs/scheduled-jobs)
- [Optimizely CMS 13 scheduled jobs](https://docs.optimizely.com/cms-13/docs/scheduled-jobs-through-code)
- [Azure concurrent blob reads/writes](https://learn.microsoft.com/en-us/azure/storage/blobs/concurrency-manage)
- [Azure append blocks, limits, and conditional replay](https://learn.microsoft.com/en-us/rest/api/storageservices/append-block)
- [.NET cooperative cancellation](https://learn.microsoft.com/en-us/dotnet/standard/threading/cancellation-in-managed-threads)
- [Application Insights custom operations and async correlation](https://learn.microsoft.com/en-us/previous-versions/azure/azure-monitor/app/classic-api#parallel-operations-processing-and-tracking)
