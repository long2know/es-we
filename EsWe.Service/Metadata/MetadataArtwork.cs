using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private sealed record Artwork(string State, string? FileIds, string? Target, long? AttemptedAt, string? Error = null)
    {
        internal string Outcome => State is "ready" or "missing" or "error" or "manual" ? State : "no-title";

        internal void Apply(RomRow rom, JsonObject source)
        {
            rom.GameBoxartFileIds = FileIds;
            source["artwork"] = State;
            if (Target == null) source.Remove("artworkTarget");
            else source["artworkTarget"] = Target;
            if (AttemptedAt == null) source.Remove("artworkAttemptedAt");
            else source["artworkAttemptedAt"] = AttemptedAt;
            if (Error == null) source.Remove("artworkError");
            else source["artworkError"] = Error;
        }
    }

    private static string[] UniqueNames(params string?[] names) =>
        names.OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToArray();

    private static string[] ProviderCoverNames(ProviderMatch? match, string? title) =>
        UniqueNames(ProviderString(match?.Libretro, "name"), ProviderString(match?.Launchbox, "name"), title);

    private static string[] CurrentCoverNames(RomRow rom, JsonObject source)
    {
        if ((source["artworkMatch"] ?? source["catalogMatch"]) is JsonObject selection)
        {
            if (selection["coverNames"] is JsonArray names)
                return names.Select(name => name!.GetValue<string>()).ToArray();
            return UniqueNames(ProviderString(selection, "name"), ProviderString(selection, "shortName"));
        }
        if (ManualFields(source).Contains("gameName"))
            return UniqueNames(rom.GameName);
        ProviderMatch? stored = null;
        if (rom.RawGameMetadata != null)
        {
            try
            {
                stored = ReadMatch(JsonNode.Parse(rom.RawGameMetadata));
            }
            catch (Exception error) when (error is JsonException or MetadataFailure) { }
        }
        return ProviderCoverNames(stored, rom.GameName);
    }

    private static bool ManualArtwork(RomRow rom, JsonObject source) =>
        source["artwork"]?.GetValue<string>() == "manual" ||
        rom.GameBoxartFileIds?.Split(',').Any(id => !id.StartsWith("metadata/", StringComparison.Ordinal)) == true;

    private static string ImageExtension(string mime, ReadOnlySpan<byte> bytes) => mime switch
    {
        "image/png" when bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]) => "png",
        "image/jpeg" when bytes.StartsWith((ReadOnlySpan<byte>)[0xff, 0xd8, 0xff]) => "jpg",
        "image/webp" when bytes.StartsWith("RIFF"u8) && bytes.Length >= 12 && bytes[8..].StartsWith("WEBP"u8) => "webp",
        _ => throw new MetadataFailure("Cover provider image does not match its declared image type")
    };

    private async Task<string?> CacheCoverAsync(RomRow rom, JsonObject source, string system, string title, CancellationToken ct)
    {
        var origin = CoverUrls.Thumbnail(system, title);
        var mirror = CoverUrls.Mirror(system, title);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var http = Http.CreateClient("mounted-metadata");
        foreach (var url in new[] { origin, mirror })
        {
            if (url == null) continue;
            CheckMetadataPolicy();
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotFound) continue;
            if (!response.IsSuccessStatusCode)
                throw new MetadataFailure($"Cover provider returned HTTP {(int)response.StatusCode}");
            var mime = response.Content.Headers.ContentType?.MediaType;
            if (mime is not ("image/png" or "image/jpeg" or "image/webp"))
                throw new MetadataFailure("Cover provider returned an unsupported image type");
            var bytes = await ReadProviderBytesAsync(response, 10, "Cover provider image", timeout.Token);
            var extension = ImageExtension(mime, bytes);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.UTF8.GetBytes(origin));
            hash.AppendData(bytes);
            var key = Convert.ToHexStringLower(hash.GetHashAndReset())[..24];
            var id = $"metadata/{rom.Id}/{source["revision"]!.GetValue<string>()}-{key}.{extension}";
            if (!File.Exists(Storage.PathFor(Options, id)))
            {
                using var content = new MemoryStream(bytes, writable: false);
                await Storage.PutAsync(Options, id, content, ct);
            }
            return id;
        }
        return null;
    }

    private async Task<Artwork> ResolveArtworkAsync(RomRow rom, JsonObject source, string[] names, CancellationToken ct,
        bool retry, bool refresh = false, bool automatic = false)
    {
        var current = new Artwork(source["artwork"]?.GetValue<string>() ?? "pending", rom.GameBoxartFileIds,
            source["artworkTarget"]?.GetValue<string>(), source["artworkAttemptedAt"]?.GetValue<long>(),
            source["artworkError"]?.GetValue<string>());
        if (ManualArtwork(rom, source))
            return current with { State = "manual", Error = null };

        var system = PlatformRegistry.All[CatalogPlatform(rom, source)].LibretroName;
        string? Target(string? name) => string.IsNullOrEmpty(name) ? null : MountedFs.Hash(CoverUrls.Thumbnail(system, name));
        var target = Target(names.FirstOrDefault());
        var previous = current.Target ?? Target(CurrentCoverNames(rom, source).FirstOrDefault());
        var changed = target != previous;
        var failed = current.State is "missing" or "error";
        if (!changed && !string.IsNullOrEmpty(current.FileIds) && !refresh)
            return current with { State = failed ? current.State : "ready", Target = target };
        if ((!changed && !retry && failed) || (automatic && !AutomaticMetadataEnabled))
            return changed ? new Artwork("pending", null, target, null) : current with { Target = target };

        var attempt = new Artwork("missing", changed ? null : current.FileIds, target, Api.Now());
        try
        {
            var candidates = AmigaSystem(rom.Platform)
                ? names.Concat(names.Select(AmigaCatalog.CoverTitle)).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().Take(3)
                : names;
            foreach (var title in candidates)
            {
                var id = await CacheCoverAsync(rom, source, system, title, ct);
                if (id != null)
                    return attempt with { State = "ready", FileIds = id };
            }
            return attempt;
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is not ApiError { Code: "metadata-policy" })
        {
            var message = error switch
            {
                MetadataFailure => error.Message,
                OperationCanceledException => "Cover provider timed out",
                IOException or ApiError or UnauthorizedAccessException => "Cover cache unavailable",
                _ => "Cover provider request failed"
            };
            return attempt with { State = "error", Error = message };
        }
    }

    internal async Task<string> RetryGameArtworkAsync(RomRow rom, CancellationToken ct)
    {
        var source = MetadataSource(rom);
        CheckMetadataSource(rom, source);
        return await RetryCoverAsync(rom, source, null, ct);
    }

    private async Task<string> RetryCoverAsync(RomRow rom, JsonObject source, MetadataJob? job, CancellationToken ct)
    {
        CheckMetadataPolicy();
        if (ManualArtwork(rom, source)) return "manual";
        CheckLegacyCatalog(rom, source);
        var names = CurrentCoverNames(rom, source);
        var selection = source["artworkMatch"] ?? source["catalogMatch"];
        if (AmigaSystem(rom.Platform) && names.Length > 0 && selection?["coverNames"] == null)
        {
            var amiga = await AmigaCatalogAsync(CatalogPlatform(rom, source), job, ct);
            var id = source["artworkMatch"] == null ? source["catalogMatch"]?["id"]?.GetValue<string>() : null;
            names = amiga.CoverNames(names[0], id) ?? [];
            if (selection != null && !string.IsNullOrEmpty(rom.GameBoxartFileIds) && names.Length > 0)
                names = UniqueNames([selection["name"]?.GetValue<string>(), .. names]);
        }
        if (names.Length == 0) return "no-title";
        var artwork = await ResolveArtworkAsync(rom, source, names, ct, retry: true, refresh: job == null);
        if (job == null) CheckMetadataSource(rom, source);
        artwork.Apply(rom, source);
        SaveMetadata(rom, source);
        return artwork.Outcome;
    }
}
