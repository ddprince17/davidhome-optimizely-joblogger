# DavidHome JobLogger for Optimizely CMS

View live logs and previous scheduled job runs in the CMS backoffice. The Monaco viewer supports filtering and downloads. Azure Blob Storage persists reports across application instances, and the optional Application Insights provider correlates each execution with its telemetry.

## Install the adapter for your CMS version

| Site | Run in the CMS web project |
| --- | --- |
| CMS 12 on .NET 8 or .NET 10 | `dotnet add package DavidHome.Optimizely.JobLogger.CMS12 --version {{version}}` |
| CMS 13 on .NET 10 | `dotnet add package DavidHome.Optimizely.JobLogger.CMS13 --version {{version}}` |

CMS 13 sites upgrading from beta.24 or beta.25 should run `dotnet remove package DavidHome.Optimizely.JobLogger` before installing the CMS 13 adapter above. Update any direct references to the shared packages to `{{version}}` and refresh the project's NuGet lock file if it uses one.

**Upgrading from beta.28 or earlier.** Rebuild your jobs and services. A job named `InventoryCheck` must inherit from `ReportScheduledJobBase<InventoryCheck>` and pass its injected `IJobLogger<InventoryCheck>` to the base constructor. Use the same type in participating services. Each job type has its own report and cancellation token within a scope. Use `logger.Execution` in place of direct `IJobExecution` or `JobExecutionContext` injection.

Choose one adapter per application. Both include the shared Core library, Azure Blob provider and protected viewer. Register JobLogger after CMS services.

```csharp
services.AddDavidHomeJobLogger(configuration)
    .AddAzureBlobStorage();
```

Configure `DavidHome:JobLogger:AzureBlob` for your storage account. The default connection uses the local Azurite emulator. Grant **JobLogger / ViewLogs** to the CMS roles that should read logs.

Derive your scheduled job from `ReportScheduledJobBase<TJob>`, pass the injected `IJobLogger<TJob>` to the base constructor, and override `ExecuteJobAsync(CancellationToken)`. The **View live job logs** link opens read-only Monaco. The final CMS history entry links to each saved copy and reports the outcome and storage results.

## Shared packages

| Package | When to use it |
| --- | --- |
| `DavidHome.Optimizely.JobLogger.Core` | Capture structured messages and execution reports, or implement a storage provider. |
| `DavidHome.Optimizely.JobLogger.Storage.AzureBlob` | Persist job history and stream append-blob logs across application instances. |
| `DavidHome.Optimizely.JobLogger.Telemetry.ApplicationInsights` | Correlate execution telemetry with the application's existing Application Insights client. |

Use version `{{version}}` for all JobLogger packages in the same application. The repository README includes the compiled scheduled job example, storage configuration and viewer permissions. [Read the documentation for this package version]({{source}})
