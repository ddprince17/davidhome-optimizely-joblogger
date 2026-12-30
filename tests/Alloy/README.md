# JobLogger on the Alloy sample site

From the repository root, run both CMS versions and the real Playwright scenarios with:

```bash
tests/Alloy/run.sh all
```

Use `tests/Alloy/run.sh 12` or `tests/Alloy/run.sh 13` for one host. A failed build, missing runtime, unavailable database, failed content import, missing scheduled job, or failed browser check exits nonzero. The runner prints a new private temporary log directory containing package, publish, host and browser output. Set `JOBLOGGER_LOGS_PARENT` to an existing directory to retain those logs elsewhere.

| Web project | Target | Alloy generator | CMS package | Local JobLogger adapter |
| --- | --- | --- | --- | --- |
| `Cms12/Alloy.Cms12.csproj` | .NET 8 | EPiServer.Templates 1.7.2 | EPiServer.CMS 12.34.7 | DavidHome.Optimizely.JobLogger.CMS12 |
| `Cms13/Alloy.Cms13.csproj` | .NET 10 | EPiServer.Templates 2.0.1 | EPiServer.CMS 13.0.0 | DavidHome.Optimizely.JobLogger.CMS13 |

Both web projects build the MVC models, controllers, views, assets and localization from the official `dotnet new epi-alloy-mvc --name Alloy` template. The runner checks each template package's SHA-256 and generates it into the project's `Site` directory in a temporary build tree. `AlloyHost.props` also accepts `-p:AlloySite=/path/to/generated/Alloy` for local development. The published website runs the template's own `Startup` and imports its `DefaultSiteContent.episerverdata` on the first request. The shared test bootstrap adds JobLogger, two real Azure Blob providers, and normal ASP.NET Identity users. See the [official CMS 12 Alloy installation instructions](https://docs.optimizely.com/cms-12/docs/installing-optimizely-net-5).

## Local setup

- Use a Linux x86-64 Docker engine capable of running Microsoft's SQL Server Developer image, with sufficient RAM for SQL Server, the CMS and the browsers. The runner starts SQL Server 2022 and Azurite on dynamically assigned loopback ports, with fresh credentials, databases and blob containers. It removes its own containers and volumes on exit. Running the suite accepts the SQL Server Developer image EULA for the disposable development instance.
- Install a .NET 10 SDK, ASP.NET Core runtimes 8 and 10, Node.js with npm, Bash, Git, curl, unzip, cmp, OpenSSL and GNU coreutils. `JOBLOGGER_DOTNET` can point to an isolated `dotnet` installation containing both runtimes.
- Allow access to NuGet.org, the Optimizely NuGet feed, npm, Playwright's browser downloads and Microsoft's container registry. The runner performs the locked browser dependency install and installs Chromium and Firefox. Set `PLAYWRIGHT_BROWSERS_PATH` to reuse a local browser cache. On Linux, install the OS libraries required by the Playwright browsers.

## Testing local package and browser changes

By default the runner stages the current working tree, including edits, deletions and new nonignored source and test files. Each run builds the Monaco frontend once, packs Models, Contracts, Core, Azure Blob storage and the selected CMS adapters into a temporary NuGet feed, and publishes the web projects against those packages. Their publish output includes `modules/_protected/DavidHome.Optimizely.JobLogger/DavidHome.Optimizely.JobLogger.zip`.

Set `JOBLOGGER_SOURCE_REF` to build the production packages from a specific local commit. Set `JOBLOGGER_BROWSER_REF` to select a committed browser suite and its shared UI checks. The host project definitions and lifecycle scripts always come from the current checkout.

```bash
JOBLOGGER_SOURCE_REF=feature/cms12-cms13-github \
JOBLOGGER_BROWSER_REF=test/joblogger-viewer-browsers \
tests/Alloy/run.sh all
```

For packages already built locally, set `JOBLOGGER_FEED` to their absolute directory and `JOBLOGGER_PACKAGE_VERSION` to their common exact version. The feed must contain Models, Contracts, Core, Storage.AzureBlob and the selected adapter(s). JobLogger package IDs are mapped to that feed. The browser suite runs once per live host with `npm --prefix tests/browser run live -- --url <loopback-url> --cms <major>`.

## Fixture contract

The CMS registers **Alloy inventory audit** and **Alloy failed audit** through its scheduler attribute for each version. The inventory job loads the imported Alloy start page, writes information, warning and error entries, and waits for the browser to create the runner's per-host `JOBLOGGER_RELEASE_FILE`.

With the live inventory report open in Monaco, the browser starts the failed audit in another tab. It checks that the failure has its own CMS history row and download, and that the inventory report keeps streaming. The browser creates a `.checkpoint` file and waits for a new line in Monaco before allowing the inventory job to finish. It checks both inventory downloads for unrelated entries, reopens the Archive report from History and cancels a fresh execution with the native Stop button. Both `AzureBlob` and `Archive` write to independent containers in the private emulator.

The runner supplies the two identities and their shared, per-run password through `JOBLOGGER_ADMIN_USER`, `JOBLOGGER_EDITOR_USER` and `JOBLOGGER_PASSWORD`. The admin belongs to WebAdmins, WebEditors and JobLogReaders. The other account belongs to WebEditors. The CMS permission repository grants the production `JobLogger/ViewLogs` permission to JobLogReaders. Both accounts sign in through the site's own CMS login.
