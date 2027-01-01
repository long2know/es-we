using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Config = EsWe.Service.ScraperSettings.Config;

namespace EsWe.Service;

internal sealed record ScrapeSelection(string[] Assets, IReadOnlySet<string> Overwrite);

internal sealed partial class Scraper(MountedLibrary library, IHostApplicationLifetime lifetime) : BackgroundService
{
    private readonly ScraperSettings settings = new();
    private readonly Lock choicesLock = new();
    private readonly Queue<Choice> choices = new();
    private int writing;

    private sealed record Choice(string User, string RomId, string Snapshot, string Provider, Config Config, Candidate Match)
    {
        internal string Id { get; } = NewId();
        internal long Expires { get; } = Environment.TickCount64 + 10 * 60_000;
    }

    private static string NewId() => RandomNumberGenerator.GetHexString(64, lowercase: true);

    internal object Settings(Dictionary<string, string>? changes = null)
    {
        var config = settings.Read(library.Options, changes);
        return new
        {
            config.Provider,
            config.Language,
            config.Region,
            networkAllowed = library.Options.SharedRomMetadataEnabled,
            configured = new
            {
                screenscraper = config.Configured("screenscraper"),
                thegamesdb = config.Configured("thegamesdb")
            },
            systems = library.ScrapeSystems()
        };
    }

    private Config RequireProvider(string provider)
    {
        library.CheckMetadataPolicy();
        var config = settings.Read(library.Options);
        return config.Configured(provider) ? config :
            throw new ApiError(409, "The scraper provider is not configured", "scraper-unconfigured");
    }

    private void TakeWriter()
    {
        if (Interlocked.CompareExchange(ref writing, 1, 0) != 0)
            throw new ApiError(409, "Another scraper operation is writing to the library", "scraper-busy");
    }

    private void RemoveExpired()
    {
        while (choices.TryPeek(out var first) && first.Expires <= Environment.TickCount64)
            choices.Dequeue();
    }

    private Choice RequireChoice(string user, string id, bool preview)
    {
        library.CheckMetadataPolicy();
        lock (choicesLock)
        {
            RemoveExpired();
            var choice = choices.FirstOrDefault(c => c.User == user && (preview
                ? c.Match.Media.Any(asset => asset.Id == id && asset.Kind != "manuals")
                : c.Id == id)) ?? throw new ApiError(404, "Scraper match not found or expired");
            settings.RequireCurrent(choice.Config);
            return choice;
        }
    }

    internal async Task<object> SearchAsync(string user, string romId, string provider, string? query, CancellationToken ct)
    {
        var config = RequireProvider(provider);
        var target = library.ScrapeRom(romId);
        var matches = await LookupAsync(target, provider, config, query, batch: false, includeMetadata: true, ct);
        library.ScrapeRom(romId, target.Snapshot);
        settings.RequireCurrent(config);
        var selection = matches.Take(12).Select(match => new Choice(user, romId, target.Snapshot, provider, config, match)).ToArray();
        lock (choicesLock)
        {
            RemoveExpired();
            foreach (var choice in selection) choices.Enqueue(choice);
            while (choices.Count > 128) choices.Dequeue();
        }
        return new
        {
            target.Snapshot,
            target.Existing,
            candidates = selection.Select(choice => new
            {
                candidateId = choice.Id,
                choice.Match.Metadata,
                media = choice.Match.Media.Select(asset => asset.Kind == "manuals"
                    ? (object)new { asset.Kind } : new { asset.Kind, previewId = asset.Id })
            })
        };
    }

    internal async Task<EsdeAsset> PreviewAsync(string user, string id, CancellationToken ct)
    {
        var choice = RequireChoice(user, id, preview: true);
        library.ScrapeRom(choice.RomId, choice.Snapshot);
        var file = choice.Match.Media.Single(media => media.Id == id);
        var asset = await DownloadAsync(choice.Config, choice.Provider, file, preview: true, ct);
        library.ScrapeRom(choice.RomId, choice.Snapshot);
        settings.RequireCurrent(choice.Config);
        return asset;
    }

    internal async Task<EsdeWriteResult> ApplyAsync(string user, string romId, string snapshot, string candidateId,
        ScrapeSelection selection, CancellationToken ct)
    {
        var choice = RequireChoice(user, candidateId, preview: false);
        if (choice.RomId != romId || choice.Snapshot != snapshot)
            throw new ApiError(409, "The scraper match is for a different game or revision", "metadata-stale");
        TakeWriter();
        try
        {
            var target = library.ScrapeRom(romId, snapshot);
            return await WriteAsync(target, choice.Provider, choice.Config, choice.Match, selection, null, ct);
        }
        finally
        {
            Volatile.Write(ref writing, 0);
        }
    }

    private async Task<EsdeWriteResult> WriteAsync(ScrapeTarget target, string provider, Config config, Candidate candidate,
        ScrapeSelection selection, Job? job, CancellationToken ct)
    {
        JsonObject? metadata = null;
        var files = new List<EsdeAsset>();
        foreach (var kind in selection.Assets)
        {
            if (!target.Needs(kind, selection.Overwrite)) continue;
            if (kind == "metadata")
                metadata = candidate.Metadata.DeepClone().AsObject();
            else if (candidate.Media.FirstOrDefault(asset => asset.Kind == kind) is { } remote)
                files.Add(await DownloadAsync(config, provider, remote, preview: false, ct));
        }

        if (metadata == null && files.Count == 0) return new([], selection.Assets);
        settings.RequireCurrent(config);
        library.CheckMetadataPolicy();
        if (job != null) job.Refresh = true;
        try
        {
            var result = await library.ApplyEsdeOverlayAsync(target.Rom, metadata, files, selection.Overwrite, ct);
            return new(result.Written, selection.Assets.Except(result.Written).ToArray());
        }
        finally
        {
            // Once an atomic rename has happened, disconnecting must not leave the visible index stale.
            if (job == null) await library.RefreshEsdeOverlayAsync(lifetime.ApplicationStopping);
        }
    }

    public override void Dispose()
    {
        base.Dispose();
        mediaCache.Dispose();
        requests.Dispose();
    }
}
