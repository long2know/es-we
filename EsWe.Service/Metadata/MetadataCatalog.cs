using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private readonly Lock catalogLock = new();
    private readonly Dictionary<string, GameCatalog> cachedCatalogs = new();
    private readonly LinkedList<string> catalogRecency = new();
    private readonly Dictionary<string, Task<GameCatalog>> pendingCatalogs = new();

    private static bool AmigaSystem(string platform) => platform is "amiga" or "amiga600" or "amiga1200" or "amigacd32" or "cdtv";

    // MSleuth has no identifiers for these platforms. The pinned Libretro picker
    // and explicitly configured ES-DE scrapers have their own platform mappings.
    private static readonly string[] CatalogOnlyPlatforms = PlatformRegistry.All.Values
        .Where(platform => platform.OptInMount).Select(platform => platform.Name).ToArray();

    private static void RequireIdentificationProvider(string platform)
    {
        if (CatalogOnlyPlatforms.Contains(platform))
            throw new ApiError(422, "Automatic identification is unavailable for this system. Use Find match to select a title from its catalog.",
                "metadata-unsupported");
    }

    private static void CheckLegacyCatalog(RomRow rom, JsonObject source)
    {
        if (rom.Platform == "pcengine" && LegacyPcEngineAlias(MediaPath(source).Split('/', 2)[0]))
            throw UnsupportedCatalog();
    }

    private static string CatalogPlatform(RomRow rom, JsonObject source)
    {
        var system = source["path"]!.GetValue<string>().Split('/', 2)[0].ToLowerInvariant();
        return rom.Platform switch
        {
            "amiga600" or "amiga1200" => "amiga",
            "amiga" when system is "amigacd32" or "cdtv" => system,
            _ => rom.Platform
        };
    }

    private static ApiError MetadataStale() =>
        new(409, "The game changed; reload or search again. The newer edit was preserved", "metadata-stale");

    private static ApiError MetadataUnavailable() =>
        new(503, "Mounted source is unavailable or unsafe; rescan required", "source-unavailable");

    private static ApiError CatalogUnavailable() =>
        new(502, "The game catalog is temporarily unavailable", "catalog-provider");

    private static ApiError UnsupportedCatalog() =>
        new(422, "No matching catalog is available for this mounted system", "catalog-unsupported");

    internal void CheckMetadataPolicy(bool repair = true)
    {
        if (!Options.EnableSharedRomLibrary || !Options.SharedRomMetadataEnabled)
            throw new ApiError(403, "Mounted metadata network access is disabled by server policy",
                repair ? "metadata-policy" : null);
    }

    private static JsonObject MetadataSource(RomRow rom)
    {
        if (rom.MountedSource == null || JsonNode.Parse(rom.MountedSource) is not JsonObject source ||
            source["available"]?.GetValue<bool>() != true)
            throw MetadataUnavailable();
        return source;
    }

    private MountedFile CheckMetadataSource(RomRow rom, JsonObject source)
    {
        CheckMetadataPolicy();
        try
        {
            var file = ResolveMetadata(rom.FileId);
            return file.Revision == source["revision"]?.GetValue<string>() ? file : throw MetadataStale();
        }
        catch (ApiError error) when (error.Status == 409)
        {
            throw MetadataStale();
        }
        catch (Exception error) when (error is ApiError or IOException or UnauthorizedAccessException)
        {
            throw MetadataUnavailable();
        }
    }

    private string CheckCatalogSource(RomRow rom, JsonObject source)
    {
        CheckMetadataSource(rom, source);
        CheckLegacyCatalog(rom, source);
        return CatalogPlatform(rom, source);
    }

    private static string MatchSnapshot(RomRow rom)
    {
        // Preserve Drizzle's field order, ISO dates and JSON.stringify string escaping.
        var row = Api.Wire(rom);
        string[] keys = ["fileName", "gameBoxartFileIds", "gameDescription", "gameDeveloper", "gameGenres",
            "gameName", "gamePlayers", "gamePublisher", "gameRating", "gameReleaseDate", "gameReleaseYear",
            "gameThumbnailFileIds", "launchboxGameId", "libretroGameId", "platform", "rawGameMetadata",
            "createdAt", "id", "status", "updatedAt", "fileId", "userId", "mountedSource"];
        return MountedFs.Hash("{" + string.Join(',', keys.Select(key => Field(key, row[key]))) + "}");

        static string Field(string name, JsonNode? node) => MountedFs.JsonString(name) + ":" + JsonValue(node);
        static string JsonValue(JsonNode? node) => node switch
        {
            null => "null",
            JsonObject obj => "{" + string.Join(',', obj.Select(pair => Field(pair.Key, pair.Value))) + "}",
            JsonArray array => "[" + string.Join(',', array.Select(JsonValue)) + "]",
            _ when node.GetValueKind() == JsonValueKind.String => MountedFs.JsonString(node.GetValue<string>()),
            _ => node.ToJsonString()
        };
    }

    internal async Task<JsonObject> SearchMatchesAsync(RomRow rom, string query, CancellationToken ct)
    {
        var platform = CheckCatalogSource(rom, MetadataSource(rom));
        var key = GameCatalog.Normalize(query);
        var candidates = key.Length == 0 ? new JsonArray() :
            (await CatalogAsync(platform).WaitAsync(ct)).Search(key);
        return new JsonObject { ["candidates"] = candidates, ["snapshot"] = MatchSnapshot(rom) };
    }

    private async Task<AmigaCatalog> AmigaCatalogAsync(string platform, MetadataJob? job, CancellationToken ct)
    {
        CheckMetadataPolicy();
        // Keep failed loads in this job only. A later retry may contact the provider again.
        Task<GameCatalog> pending;
        if (job == null)
            pending = CatalogAsync(platform);
        else if (!job.Catalogs.TryGetValue(platform, out pending!))
            job.Catalogs[platform] = pending = CatalogAsync(platform);
        return (await pending.WaitAsync(ct)).Amiga ?? throw UnsupportedCatalog();
    }

    private Task<GameCatalog> CatalogAsync(string platform)
    {
        CheckMetadataPolicy();
        lock (catalogLock)
        {
            if (cachedCatalogs.TryGetValue(platform, out var catalog))
            {
                catalogRecency.Remove(platform);
                catalogRecency.AddLast(platform);
                return Task.FromResult(catalog);
            }
            if (pendingCatalogs.TryGetValue(platform, out var pending))
                return pending;
            if (pendingCatalogs.Count >= 2)
                return Task.FromException<GameCatalog>(CatalogUnavailable());
            return pendingCatalogs[platform] = LoadCatalogAsync(platform);
        }
    }

    private async Task<GameCatalog> LoadCatalogAsync(string platform)
    {
        await Task.Yield();
        try
        {
            var system = Uri.EscapeDataString(PlatformRegistry.All[platform].LibretroName);
            var url = $"https://raw.githubusercontent.com/libretro/libretro-database/{GameCatalog.Revision}/rdb/{system}.rdb";
            using var http = Http.CreateClient("mounted-metadata");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            CheckMetadataPolicy();
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != "application/octet-stream")
                throw CatalogUnavailable();
            var limit = platform == "amiga" ? 11 : 10;
            var bytes = await ReadProviderBytesAsync(response, limit, "Libretro catalog", timeout.Token);
            var catalog = new GameCatalog(platform, bytes);
            lock (catalogLock)
            {
                cachedCatalogs[platform] = catalog;
                catalogRecency.AddLast(platform);
                if (catalogRecency.Count > 3)
                {
                    cachedCatalogs.Remove(catalogRecency.First!.Value);
                    catalogRecency.RemoveFirst();
                }
            }
            return catalog;
        }
        catch (Exception error) when (error is not ApiError)
        {
            throw CatalogUnavailable();
        }
        finally
        {
            lock (catalogLock)
                pendingCatalogs.Remove(platform);
        }
    }
}
