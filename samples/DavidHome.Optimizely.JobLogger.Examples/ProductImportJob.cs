using DavidHome.Optimizely.JobLogger.Contracts;
using EPiServer.Scheduler;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Examples;

[ScheduledJob(DisplayName = "Product import", GUID = "44ca39ab-3b8b-4f62-a220-d5b5d8839127")]
public sealed class ProductImportJob(IJobLogger<ProductImportJob> logger, IProductImportService<ProductImportJob> importer) : ReportScheduledJobBase<ProductImportJob>(logger)
{
    protected override string JobDisplayName
    {
        get
        {
            return "Product import";
        }
    }

    protected override async Task ExecuteJobAsync(CancellationToken cancellationToken)
    {
        var statistics = new ImportStatistics();
        Logger.Statistics = statistics;
        Logger.SummaryTemplate = "Imported {{Imported}} products.";
        statistics.Imported = await importer.ImportAsync(cancellationToken);
    }
}

public sealed class ImportStatistics
{
    public int Imported
    {
        get; set;
    }
}

public interface IProductImportService<TJob>
{
    Task<int> ImportAsync(CancellationToken cancellationToken);
}

public sealed class ProductImportService<TJob>(IJobLogger<TJob> logger) : IProductImportService<TJob>
{
    public async Task<int> ImportAsync(CancellationToken cancellationToken)
    {
        using var scope = logger.BeginScope("Product import");
        for (var index = 0; index < 5; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Replace this with your real I/O, passing cancellationToken to each operation.
            await Task.Delay(10, cancellationToken);
            logger.LogInformation("Imported product {ProductNumber}", index + 1);
        }

        return 5;
    }
}

public static class ExampleRegistration
{
    public static void AddJobReporting(IServiceCollection services, IConfiguration configuration)
    {
        services.AddDavidHomeJobLogger(configuration).AddAzureBlobStorage().AddApplicationInsightsOperations();
        services.AddScoped(typeof(IProductImportService<>), typeof(ProductImportService<>));
    }
}
