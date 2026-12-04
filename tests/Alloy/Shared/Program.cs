using System.Diagnostics;
using System.Reflection;
using EPiServer.Data;
using EPiServer.Scheduler;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace Alloy;

internal static class Program
{
    public static async Task Main(string[] args)
    {
        using var host = Host.CreateDefaultBuilder(args)
            .ConfigureCmsDefaults()
            .ConfigureWebHostDefaults(web => web.UseStartup<Startup>().ConfigureServices((context, services) =>
            {
                services.AddDataProtection().PersistKeysToFileSystem(
                    new DirectoryInfo(Path.Combine(context.HostingEnvironment.ContentRootPath, "App_Data", "keys")));
                services.Configure<DataAccessOptions>(options => options.CreateDatabaseSchema = true);
                services.Configure<SchedulerOptions>(options => options.Enabled = false);
                var logger = services.AddDavidHomeJobLogger(context.Configuration, options =>
                {
                    options.FlushInterval = TimeSpan.FromMilliseconds(100);
                    options.HeartbeatInterval = TimeSpan.FromSeconds(1);
                });
                foreach (var name in new[] { "AzureBlob", "Archive" })
                {
                    logger.AddAzureBlobStorage(options =>
                    {
                        options.ConnectionString = context.Configuration.GetConnectionString("JobLogBlobs");
                        options.ContainerName = $"joblogs-{Environment.Version.Major}-{name.ToLowerInvariant()}";
                        options.PollInterval = TimeSpan.FromMilliseconds(150);
                    }, name);
                }
            }))
            .Build();

        await host.StartAsync();
        try
        {
            await PrepareSiteAsync(host.Services);
            await host.WaitForShutdownAsync();
        }
        finally
        {
            await host.StopAsync();
        }
    }

    private static async Task PrepareSiteAsync(IServiceProvider host)
    {
        using var scope = host.CreateScope();
        var services = scope.ServiceProvider;
        var addresses = services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>();
        var url = new Uri(addresses.Addresses.Single());
        if (!url.IsLoopback)
        {
            throw new InvalidOperationException("The Alloy test website requires a loopback address.");
        }

        await TestAccounts.CreateAsync(services);
        // A first request imports the template's DefaultSiteContent.episerverdata into the fresh CMS database.
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        var html = await http.GetStringAsync(url);
        if (!html.Contains("Alloy Plan", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The public start page did not render the Alloy product catalogue.");
        }
        var start = InventoryAudit.GetStartPage(services.GetRequiredService<IContentLoader>());
        await WaitForJobsAsync(services.GetRequiredService<IScheduledJobRepository>());

        var cms = typeof(IContentLoader).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var shell = typeof(EPiServer.Shell.Paths).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Console.WriteLine($"ALLOY_READY {url} CMS {cms} .NET {Environment.Version} Shell {shell} start page {start.ContentLink.ID} ({start.Name})");
    }

    private static async Task WaitForJobsAsync(IScheduledJobRepository jobs)
    {
        // CMS 12 synchronizes job plug-ins to SQL on a background task after InitComplete.
        Guid[] expected = [Guid.Parse(InventoryAudit.Id), Guid.Parse(FailedAudit.Id)];
        var timer = Stopwatch.StartNew();
        while (expected.Any(id => jobs.Get(id) is null))
        {
            if (timer.Elapsed >= TimeSpan.FromSeconds(30))
            {
                throw new InvalidOperationException("The CMS did not register both Alloy audit jobs.");
            }
            await Task.Delay(200);
        }
    }
}
