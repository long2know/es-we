using System.Globalization;
using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;

namespace EsWe.Service;

internal sealed record EsdeFieldPreview(string Field, string? Before, string After);
internal sealed record EsdeGamePreview(string Path, List<EsdeFieldPreview> Fields);
internal sealed record EsdeMediaPreview(string Kind, string FileId);

internal sealed record EsdeChange(string Path, string Change, Func<Stream> Open, long? MediaBytes = null)
{
    internal EsdeMediaPreview? Media { get; init; }
    internal int ChangedGames { get; init; }
    internal List<EsdeGamePreview>? Games { get; init; }

    internal object Describe()
    {
        if (Media != null) return new { Path, Change, Bytes, Media };
        if (Games != null) return new { Path, Change, Bytes, ChangedGames, Games };
        return new { Path, Change, Bytes };
    }

    internal long Bytes
    {
        get
        {
            if (MediaBytes is { } length) return length;
            using var xml = Open();
            return xml.Length;
        }
    }
}

internal sealed partial class EsdeIndex
{
    internal bool HasOverlay => overlayTargets.Count != 0 || gamelists.Values.Any(list => list.Overlay != null);

    private static readonly Regex PrivateText = new(
        @"\\|://|(?:^|[\s""'(=:])(?:~/|/[^\s])|screenscraper|thegamesdb|\b(?:api[_ -]?key|password|token|secret)\s*[:=]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static string PreviewValue(string field, JsonNode value)
    {
        const int limit = 200;
        if (field == "gameReleaseDate")
            return DateTimeOffset.FromUnixTimeMilliseconds(value.GetValue<long>())
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (field == "gamePlayers") return value.GetValue<int>().ToString(CultureInfo.InvariantCulture);

        var text = value.GetValue<string>();
        if (PrivateText.IsMatch(text)) return "…";
        if (text.Length <= limit) return text;
        var end = limit - 1;
        if (char.IsHighSurrogate(text[end - 1])) end--;
        return text[..end] + "…";
    }

    private static EsdeGamePreview PreviewGame(Game game, JsonObject? original, JsonObject overlay)
    {
        var fields = new List<EsdeFieldPreview>();
        foreach (var (field, value) in overlay)
        {
            var before = original?[field];
            if (value == null || JsonNode.DeepEquals(value, before)) continue;
            fields.Add(new(field, before == null ? null : PreviewValue(field, before), PreviewValue(field, value)));
        }
        return new(DesktopPath(game), fields);
    }

    internal async Task<List<EsdeChange>> ChangesAsync(string? system,
        IReadOnlyDictionary<string, (string Revision, string? Playlist)> visible, CancellationToken ct, bool preview)
    {
        bool Include(Game game) => visible.TryGetValue(game.FileId, out var current) &&
            current.Revision == game.Revision && current.Playlist == game.PlaylistRevision &&
            EsdeOverlayStore.SafePath(DesktopPath(game));

        var changes = new List<EsdeChange>();
        foreach (var (name, list) in gamelists)
        {
            ct.ThrowIfCancellationRequested();
            if (list.Overlay == null || system != null && name != system) continue;
            var changedGames = 0;
            var previews = preview ? new List<EsdeGamePreview>() : null;
            foreach (var (game, match) in list.Overlay.Matches)
            {
                ct.ThrowIfCancellationRequested();
                if (match is not { Fields.Count: > 0 } || !Include(game)) continue;
                var original = list.Source?.Matches.GetValueOrDefault(game)?.Fields;
                if (JsonNode.DeepEquals(entries[game.Path]["metadata"], original)) continue;
                changedGames++;
                if (previews == null) break;
                if (previews.Count < 12) previews.Add(PreviewGame(game, original, match.Fields));
            }
            if (changedGames == 0) continue;

            AssertCurrent(name, list.Source);
            AssertCurrent(name, list.Overlay);
            // Include unchanged visible titles and fallback fields, but materialize only one system's XML at a time.
            var games = list.Games.Where(Include).ToArray();
            changes.Add(new($"{EsdeOverlayStore.Lists}/{name}/gamelist.xml",
                list.Source == null ? "added" : "modified", () => new MemoryStream(Project(games), writable: false))
            { ChangedGames = changedGames, Games = previews });
        }

        byte[]? buffer = null;
        foreach (var (fileId, media) in mediaFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (!media.Overlay || system != null && !media.Relative.StartsWith(system + "/", StringComparison.Ordinal) ||
                !Include(media.Game) || !EsdeOverlayStore.SafePath(media.Relative))
                continue;
            var file = CheckMedia(media.Root, media.Kind, media.Relative, media.Revision);
            await using var input = file.OpenRead();
            if (media.Source is { } source)
            {
                var original = CheckMedia(source.Root, source.Kind, source.Relative, source.Revision);
                await using var baseline = original.OpenRead();
                if (input.Length == baseline.Length && await EqualBytesAsync(input, baseline, buffer ??= new byte[64 * 1024], ct))
                    continue;
            }
            changes.Add(new($"{EsdeOverlayStore.Media}/{media.Relative}",
                media.Source == null ? "added" : "modified", file.OpenRead, input.Length)
            { Media = preview ? new(media.Kind, fileId) : null });
        }
        changes.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        return changes;
    }

    private static async Task<bool> EqualBytesAsync(Stream a, Stream b, Memory<byte> buffer, CancellationToken ct)
    {
        var first = buffer[..(buffer.Length / 2)];
        var second = buffer[first.Length..];
        for (var left = a.Length; left > 0; left -= first.Length)
        {
            var count = (int)Math.Min(left, first.Length);
            await a.ReadExactlyAsync(first[..count], ct);
            await b.ReadExactlyAsync(second[..count], ct);
            if (!first.Span[..count].SequenceEqual(second.Span[..count])) return false;
        }
        return true;
    }
}

internal sealed partial class MountedLibrary
{
    internal async Task<List<EsdeChange>> EsdeChangesAsync(string? system, CancellationToken ct, bool preview = false)
    {
        _ = Sources;
        var index = _snapshot.Esde ?? throw MetadataUnavailable();
        if (!index.HasOverlay) return [];
        var visible = new Dictionary<string, (string Revision, string? Playlist)>(StringComparer.Ordinal);
        using (var connection = Db.Open())
        {
            var rows = connection.Query<(string Id, string Revision, string? Playlist)>($"""
                SELECT r.file_id, json_extract(r.mounted_source, '$.revision'),
                    json_extract(r.mounted_source, '$.playlist.revision')
                FROM roms r WHERE {ActiveMounted} AND json_extract(r.mounted_source, '$.groupedBy') IS NULL
                    AND json_type(r.mounted_source, '$.esde') = 'object'
                    AND (@Prefix IS NULL OR substr(json_extract(r.mounted_source, '$.path'), 1, length(@Prefix)) = @Prefix)
                """, new { Prefix = system == null ? null : system + "/" }, buffered: false);
            foreach (var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                visible.Add(row.Id, (row.Revision, row.Playlist));
            }
        }
        try
        {
            return await index.ChangesAsync(system, visible, ct, preview);
        }
        catch (Exception error) when (EsdeIndex.SourceError(error))
        {
            throw new ApiError(503, "ES-DE overlay unavailable or unsafe");
        }
    }
}

internal static partial class Api
{
    internal static void MapEsdeOverlay(RouteGroupBuilder mounted)
    {
        mounted.MapGet("/esde/diff", (HttpContext c, MountedLibrary library) => EsdeExport(c, library, false));
        mounted.MapGet("/esde/export.zip", (HttpContext c, MountedLibrary library) => EsdeExport(c, library, true));
    }

    private static async Task<IResult> EsdeExport(HttpContext c, MountedLibrary library, bool download)
    {
        if (!IsAdmin(c)) throw new ApiError(403, "Forbidden");
        c.Response.Headers.CacheControl = "private, no-store";
        var systems = c.Request.Query["system"];
        var system = systems.Count == 0 ? null : systems.ToString();
        if (system != null && (systems.Count != 1 || MountedLibrary.ResolvePlatform(system) == null))
            return InvalidField("system");
        var preview = !download && c.Request.Query["preview"] == "1";
        var files = await library.EsdeChangesAsync(system, c.RequestAborted, preview);
        if (!download)
            return Results.Json(new { files = files.Select(file => file.Describe()) });

        c.Response.Headers["X-Content-Type-Options"] = "nosniff";
        return Results.Stream(async stream =>
        {
            await using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var file in files)
            {
                var level = file.MediaBytes == null ? CompressionLevel.Fastest : CompressionLevel.NoCompression;
                await using var input = file.Open();
                var entry = zip.CreateEntry(file.Path, level);
                await using var output = await entry.OpenAsync(c.RequestAborted);
                await input.CopyToAsync(output, c.RequestAborted);
            }
        }, "application/zip", "es-de-overlay-merge.zip");
    }
}
