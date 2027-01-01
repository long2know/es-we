using System.Text.Json;
using System.Threading.Channels;
using Config = EsWe.Service.ScraperSettings.Config;

namespace EsWe.Service;

internal sealed partial class Scraper
{
    private sealed record Progress(string State, int Total, int Processed, int Written, int Skipped, int Errors);
    private sealed record Work(Job Job, string Provider, Config Config, string? System, ScrapeSelection Selection);
    private readonly Channel<Work> pending = Channel.CreateBounded<Work>(1);
    private readonly Queue<Job> recent = new();
    private readonly Lock jobsLock = new();

    private sealed class Job(string user)
    {
        internal string Id { get; } = NewId();
        internal string User { get; } = user;
        internal bool Refresh { get; set; }
        private readonly Lock stateLock = new();
        private Progress current = new("running", 0, 0, 0, 0, 0);
        private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal (Progress Current, Task Next) Observe()
        {
            lock (stateLock) return (current, changed.Task);
        }

        internal void Publish(Progress progress)
        {
            lock (stateLock)
            {
                current = progress;
                changed.TrySetResult();
                changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
    }

    internal string StartJob(string user, string provider, string? system, ScrapeSelection selection)
    {
        var config = RequireProvider(provider);
        if (system != null && !library.ScrapeSystems().Any(item => item.System == system))
            throw new ApiError(400, "Unknown mounted system");
        TakeWriter();
        var job = new Job(user);
        lock (jobsLock)
        {
            if (lifetime.ApplicationStopping.IsCancellationRequested ||
                !pending.Writer.TryWrite(new(job, provider, config, system, selection)))
            {
                Volatile.Write(ref writing, 0);
                throw new ApiError(503, "Scraper is unavailable");
            }
            recent.Enqueue(job);
            while (recent.Count > 16) recent.Dequeue();
        }
        return job.Id;
    }

    internal async Task EventsAsync(HttpContext context, string user, string id)
    {
        Job job;
        lock (jobsLock)
            job = recent.FirstOrDefault(item => item.Id == id && item.User == user)
                ?? throw new ApiError(404, "Scraper job not found");
        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers["X-Accel-Buffering"] = "no";
        var ct = context.RequestAborted;
        while (!lifetime.ApplicationStopping.IsCancellationRequested)
        {
            var (current, next) = job.Observe();
            await response.WriteAsync("data: " + JsonSerializer.Serialize(current, JsonSerializerOptions.Web) + "\n\n", ct);
            await response.Body.FlushAsync(ct);
            if (current.State != "running") return;
            try
            {
                await next.WaitAsync(TimeSpan.FromSeconds(15), ct);
            }
            catch (TimeoutException)
            {
                // Republish current counts to keep idle proxy connections alive during a large download.
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        try
        {
            await foreach (var work in pending.Reader.ReadAllAsync(stop.Token))
                await RunJobAsync(work, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    private async Task<bool> ScrapeOneAsync(Work work, string id, CancellationToken ct)
    {
        settings.RequireCurrent(work.Config);
        var target = library.ScrapeRom(id);
        if (work.System != null && target.System != work.System) return false;
        var needed = work.Selection.Assets.Where(asset => target.Needs(asset, work.Selection.Overwrite)).ToArray();
        if (needed.Length == 0) return false;
        var candidates = await LookupAsync(target, work.Provider, work.Config, null, batch: true, needed.Contains("metadata"), ct);
        if (candidates is not [{ Confident: true }]) return false;
        var result = await WriteAsync(target, work.Provider, work.Config, candidates[0], work.Selection, work.Job, ct);
        return result.Written.Length > 0;
    }

    private async Task RunJobAsync(Work work, CancellationToken ct)
    {
        var job = work.Job;
        int total = 0, processed = 0, written = 0, skipped = 0, errors = 0;
        var failed = false;
        void Publish(string state) => job.Publish(new(state, total, processed, written, skipped, errors));
        try
        {
            var ids = library.ScrapeIds(work.System);
            total = ids.Length;
            Publish("running");
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (await ScrapeOneAsync(work, id, ct)) written++;
                    else skipped++;
                }
                catch (ApiError error) when (error.Status is 404 or 409 && error.Code != "scraper-settings-changed" ||
                    error.Code is "scraper-unsupported" or "scraper-ambiguous")
                {
                    skipped++;
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    errors++;
                    failed = error is ApiError { Code: "metadata-policy" or "scraper-settings-changed" or "scraper-quota" or "scraper-access" };
                }
                processed++;
                Publish("running");
                if (failed) break;
            }
        }
        catch (Exception)
        {
            failed = true;
        }
        finally
        {
            try
            {
                if (job.Refresh) await library.RefreshEsdeOverlayAsync(ct);
            }
            catch (Exception)
            {
                failed = true;
            }
            Volatile.Write(ref writing, 0);
            Publish(failed || ct.IsCancellationRequested || errors > 0 && errors == total ? "failed" : "completed");
        }
    }
}
