using System.Globalization;
using System.Text.Json;
using DavidHome.Optimizely.JobLogger.Contracts;
using DavidHome.Optimizely.JobLogger.Models;
using DavidHome.Optimizely.JobLogger.Plugin;
using DavidHome.Optimizely.JobLogger.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace DavidHome.Optimizely.JobLogger.Controllers;

public sealed record JobLogsViewModel(IReadOnlyList<string> Storages, string? Storage, Guid? RunId)
{
}

[Authorize]
[ViewJobLogs]
[Area(JobLogConstants.ModuleName)]
[ModuleRoute(typeof(JobLogsController))]
public sealed class JobLogsController(IEnumerable<IJobLogStorage> storage, ILogger<JobLogsController> logger) : Controller
{
    private readonly IJobLogStorage[] _storage = storage.ToArray();
    [HttpGet]
    public IActionResult Index(Guid? id = null, string? storage = null)
    {
        // History entries from previous releases contain /Index/{id} links.
        if (id.HasValue && Request.RouteValues.ContainsKey("id"))
        {
            return LocalRedirect(CmsJobLogUrlProvider.ViewerPath(id, storage));
        }

        return View(new JobLogsViewModel(_storage.Select(s => s.Name).ToArray(), storage ?? _storage.FirstOrDefault()?.Name, id));
    }

    [HttpGet]
    public async Task<IActionResult> List(string? storage = null, string? continuationToken = null, CancellationToken cancellationToken = default)
    {
        var provider = FindStorage(storage);
        if (provider is null)
        {
            return BadRequest("Unknown storage provider.");
        }

        var page = await provider.ListRunsAsync(50, continuationToken, cancellationToken);
        return new JsonResult(page, JobLogJson.Options);
    }

    [HttpGet]
    public async Task<IActionResult> Stream(Guid id, string? storage = null, long position = 0, CancellationToken cancellationToken = default)
    {
        var provider = FindStorage(storage);
        if (provider is null)
        {
            return BadRequest("Unknown storage provider.");
        }

        if (Request.Headers.TryGetValue("Last-Event-ID", out var lastEventId) && !long.TryParse(lastEventId, NumberStyles.None, CultureInfo.InvariantCulture, out position) || position < 0)
        {
            return BadRequest("Invalid stream cursor.");
        }

        if (await provider.GetRunAsync(id, cancellationToken) is null)
        {
            return NotFound();
        }

        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        Response.ContentType = "text/event-stream; charset=utf-8";
        Response.Headers.CacheControl = "no-store, no-transform";
        Response.Headers["X-Accel-Buffering"] = "no";
        await Response.WriteAsync("retry: 2000\n\n", cancellationToken);
        await Response.Body.FlushAsync(cancellationToken);
        try
        {
            await foreach (var item in provider.ReadAsync(id, position, cancellationToken: cancellationToken))
            {
                var eventName = item.Entry is not null ? "entry" : item.Run?.Outcome == JobRunOutcome.Running ? "running" : "complete";
                if (item.Entry is not null)
                {
                    await Response.WriteAsync($"id: {item.Position.ToString(CultureInfo.InvariantCulture)}\n", cancellationToken);
                }

                var json = item.Entry is not null ? JsonSerializer.Serialize(item.Entry, JobLogJson.Options) : JsonSerializer.Serialize(item.Run, JobLogJson.Options);
                await Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Could not stream execution {RunId} from {Storage}.", id, provider.Name);
            if (!cancellationToken.IsCancellationRequested)
            {
                var json = JsonSerializer.Serialize(new
                {
                    message = "The log stream is unavailable. Reopen the execution to retry."
                }, JobLogJson.Options);
                await Response.WriteAsync($"event: stream-error\ndata: {json}\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }
        }

        return new EmptyResult();
    }

    [HttpGet]
    public async Task<IActionResult> Download(Guid id, string? storage = null, CancellationToken cancellationToken = default)
    {
        var provider = FindStorage(storage);
        if (provider is null)
        {
            return BadRequest("Unknown storage provider.");
        }

        if (await provider.GetRunAsync(id, cancellationToken) is null)
        {
            return NotFound();
        }

        Response.ContentType = "text/plain; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"job-{id:D}.log\"";
        Response.Headers.CacheControl = "no-store";
        await foreach (var item in provider.ReadAsync(id, follow: false, cancellationToken: cancellationToken))
        {
            if (item.Entry is { } entry)
            {
                var line = $"{entry.Timestamp:O} [{entry.Level}] {entry.Category} {entry.Message}\n";
                if (entry.Scopes.Count > 0)
                {
                    line += $"  Scopes: {string.Join(" => ", entry.Scopes)}\n";
                }

                if (entry.Exception is not null)
                {
                    line += entry.Exception + "\n";
                }

                await Response.WriteAsync(line, cancellationToken);
            }

            if (item.Run is { Summary: not null } run)
            {
                await Response.WriteAsync($"\n{run.Summary}\n", cancellationToken);
            }
        }

        return new EmptyResult();
    }

    private IJobLogStorage? FindStorage(string? name)
    {
        return name is null ? _storage.FirstOrDefault() : _storage.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }
}
