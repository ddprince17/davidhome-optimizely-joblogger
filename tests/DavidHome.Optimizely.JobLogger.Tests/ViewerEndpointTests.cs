using System.Text;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Controllers;
using DavidHome.Optimizely.JobLogger.Models;
using DavidHome.Optimizely.JobLogger.Plugin;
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
}
