using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Controllers;
using DavidHome.Optimizely.JobLogger.Services;
using EPiServer.Shell.Modules;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Razor.Compilation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
public sealed class CmsRegistrationTests
{
    [TestMethod]
    public void RegistrationDiscoversTheControllerAndCompiledViewsInTheProtectedModule()
    {
        var services = new ServiceCollection();
        services.AddDavidHomeJobLogger();
        services.AddDavidHomeJobLogger(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var modules = provider.GetRequiredService<IOptions<ProtectedModuleOptions>>().Value.Items;
        Assert.AreEqual(1, modules.Count(module => module.Name == JobLogConstants.ModuleName));
        Assert.IsInstanceOfType<CmsJobLogUrlProvider>(provider.GetRequiredService<IJobLogUrlProvider>());

        var parts = provider.GetRequiredService<ApplicationPartManager>();
        var controllers = new ControllerFeature();
        parts.PopulateFeature(controllers);
        Assert.IsTrue(controllers.Controllers.Any(controller => controller.AsType() == typeof(JobLogsController)));
        var views = new ViewsFeature();
        parts.PopulateFeature(views);
        Assert.IsTrue(views.ViewDescriptors.Any(view => view.RelativePath == "/Areas/DavidHome.Optimizely.JobLogger/Views/JobLogs/Index.cshtml"));
        Assert.IsTrue(views.ViewDescriptors.Any(view => view.RelativePath == "/Areas/DavidHome.Optimizely.JobLogger/Views/Shared/_Layout.cshtml"));
    }
}
