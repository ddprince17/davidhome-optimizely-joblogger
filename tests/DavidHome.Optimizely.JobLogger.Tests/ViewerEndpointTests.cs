using System.Security.Claims;
using System.Security.Principal;
using System.Text;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Controllers;
using DavidHome.Optimizely.JobLogger.Models;
using DavidHome.Optimizely.JobLogger.Plugin;
using EPiServer.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DavidHome.Optimizely.JobLogger.Tests;

[TestClass]
public sealed class ViewerEndpointTests
{
    [TestMethod]
    public async Task ViewerListsCompletedRunsAndDownloadsTheSelectedProvidersLog()
    {
        var storage = new TestStorage("Archive");
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobLoggerTests.JobA>>();
        var run = await logger.Execution.BeginAsync(typeof(JobLoggerTests.JobA));
        logger.LogWarning("Import finished with one warning");
        await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded, "Import complete");

        using var body = new MemoryStream();
        var http = new DefaultHttpContext();
        http.Response.Body = body;
        var controller = new JobLogsController([storage], NullLogger<JobLogsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
        var index = (ViewResult)controller.Index(run.Id);
        var model = (JobLogsViewModel)index.Model!;
        Assert.AreEqual("Archive", model.Storage);
        Assert.AreEqual(run.Id, model.RunId);

        var list = (JsonResult)await controller.List("archive");
        var page = (JobRunPage)list.Value!;
        Assert.AreEqual(run.Id, page.Items.Single().Id);
        Assert.IsInstanceOfType<NotFoundResult>(await controller.Download(Guid.NewGuid(), "Archive"));
        Assert.IsInstanceOfType<EmptyResult>(await controller.Download(run.Id, "archive"));
        Assert.AreEqual("text/plain; charset=utf-8", http.Response.ContentType);
        Assert.AreEqual($"attachment; filename=\"job-{run.Id:D}.log\"", http.Response.Headers.ContentDisposition.ToString());
        var download = Encoding.UTF8.GetString(body.ToArray());
        var warning = storage.Entries[run.Id].Single(entry => entry.Level == LogLevel.Warning);
        StringAssert.Contains(download, $"{warning.Timestamp:O} [Warning] {warning.Category} Import finished with one warning");
        StringAssert.Contains(download, "Import complete");
    }

    [TestMethod]
    public async Task StreamUsesTheDurableReconnectCursorAndIncludesFinalSummary()
    {
        var storage = new TestStorage();
        await using var services = JobLoggerTests.CreateServices(storage);
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<IJobLogger<JobLoggerTests.JobA>>();
        var run = await logger.Execution.BeginAsync(typeof(JobLoggerTests.JobA));
        logger.LogInformation("after reconnect");
        await logger.Execution.CompleteAsync(JobRunOutcome.Succeeded, "Finished");
        using var body = new MemoryStream();
        var http = new DefaultHttpContext();
        http.Response.Body = body;
        http.Request.Headers["Last-Event-ID"] = "1";
        var controller = new JobLogsController([storage], NullLogger<JobLogsController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = http
            }
        };
        await controller.Stream(run.Id, storage.Name);
        var text = Encoding.UTF8.GetString(body.ToArray());
        Assert.IsFalse(text.Contains($"Started {run.DisplayName}", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("after reconnect", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("id: 2", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("event: complete", StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("Log storage", StringComparison.Ordinal));
        Assert.AreEqual("text/event-stream; charset=utf-8", http.Response.ContentType);
        Assert.IsTrue(http.Response.Headers.CacheControl.ToString().Contains("no-store", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task UnknownProvidersAndInvalidReconnectCursorsAreRejectedBeforeStreaming()
    {
        var http = new DefaultHttpContext();
        var controller = new JobLogsController([new TestStorage()], NullLogger<JobLogsController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = http
            }
        };
        Assert.IsInstanceOfType<BadRequestObjectResult>(await controller.Stream(Guid.NewGuid(), "missing"));
        http.Request.Headers["Last-Event-ID"] = "bad cursor";
        Assert.IsInstanceOfType<BadRequestObjectResult>(await controller.Stream(Guid.NewGuid(), "Test"));
    }

    [TestMethod]
    public void AnonymousViewRequestsAreChallengedBeforeResolvingCmsPermissionServices()
    {
        var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var context = new AuthorizationFilterContext(action, []);
        new ViewJobLogsAttribute().OnAuthorization(context);
        Assert.IsInstanceOfType<ChallengeResult>(context.Result);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void AuthenticatedViewRequestsCheckTheJobLoggerPermission(bool granted)
    {
        var identity = new ClaimsIdentity("CMS");
        var user = new ClaimsPrincipal(identity);
        var permissions = new TestPermissions(user, granted);
        using var services = new ServiceCollection().AddSingleton<PermissionService>(permissions).BuildServiceProvider();
        var http = new DefaultHttpContext { User = user, RequestServices = services };
        var context = new AuthorizationFilterContext(new ActionContext(http, new RouteData(), new ActionDescriptor()), []);

        new ViewJobLogsAttribute().OnAuthorization(context);

        Assert.AreSame(JobLogPermissions.ViewLogs, permissions.Checked);
        if (granted)
        {
            Assert.IsNull(context.Result);
        }
        else
        {
            Assert.IsInstanceOfType<ForbidResult>(context.Result);
        }
    }

    private sealed class TestPermissions(ClaimsPrincipal user, bool granted) : PermissionService
    {
        public PermissionType? Checked { get; private set; }

        public override bool IsPermitted(IPrincipal principal, PermissionType type)
        {
            Assert.AreSame(user, principal);
            Checked = type;
            return granted;
        }
    }
}
