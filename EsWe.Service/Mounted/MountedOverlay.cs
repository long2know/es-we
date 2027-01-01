using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private readonly SemaphoreSlim _overlayWrites = new(1, 1);

    private JsonObject CheckOverlayRom(SqliteConnection connection, RomRow expected, SqliteTransaction? transaction = null)
    {
        var current = connection.QuerySingleOrDefault<RomRow>("""
            SELECT * FROM roms WHERE id = @Id AND status = 1 AND user_id IS NULL AND mounted_source IS NOT NULL
                AND json_extract(mounted_source, '$.groupedBy') IS NULL
            """, new { expected.Id }, transaction) ?? throw new ApiError(404, "Mounted ROM not found");
        var source = MetadataSource(current);
        var path = MediaPath(source);
        var separator = path.IndexOf('/');
        if (separator <= 0 || ResolveIndexedPlatform(path[..separator], current.Platform) == null ||
            current.FileId != MediaFileId(source) || !EsdeOverlayStore.SafePath(path))
            throw MetadataUnavailable();
        if (MatchSnapshot(current) != MatchSnapshot(expected)) throw MetadataStale();
        AssertSourceRevision(connection, source, transaction);
        if (source["playlist"]?["discs"] is JsonArray discs && source["playlist"]?["inferred"]?.GetValue<bool>() != true)
            foreach (var disc in discs) AssertMember(connection, current.Platform, disc!.AsObject(), transaction);
        return source;
    }

    private static bool HasDatabaseValue(RomRow rom, string key) => key switch
    {
        "gameName" => !string.IsNullOrWhiteSpace(rom.GameName),
        "gameDescription" => !string.IsNullOrWhiteSpace(rom.GameDescription),
        "gamePublisher" => !string.IsNullOrWhiteSpace(rom.GamePublisher),
        "gameDeveloper" => !string.IsNullOrWhiteSpace(rom.GameDeveloper),
        "gameGenres" => !string.IsNullOrWhiteSpace(rom.GameGenres),
        "gameReleaseDate" => rom.GameReleaseDate != null || rom.GameReleaseYear != null,
        "gamePlayers" => rom.GamePlayers != null,
        _ => false
    };

    private static byte[]? UpdateOverlayList(EsdeOverlayStore.Output output, string relative, RomRow rom,
        JsonObject source, JsonObject selected, bool overwrite)
    {
        var games = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        output.Read(stream => EsdeGamelist.Read(stream, (path, fields) =>
        {
            if (!EsdeOverlayStore.SafePath(path) || !games.TryAdd(path, fields))
                throw new InvalidDataException("Unsafe or ambiguous ES-DE overlay entry");
        }));

        var local = games.GetValueOrDefault(relative) ?? new JsonObject();
        var manual = ManualFields(source);
        var changed = false;
        foreach (var (key, field) in EsdeGamelist.SelectedFields(selected))
        {
            var existing = local[key] ?? source["esde"]?["metadata"]?[key];
            if (manual.Contains(key) || !overwrite && (existing != null || HasDatabaseValue(rom, key)) ||
                JsonNode.DeepEquals(existing, field))
                continue;
            local[key] = field?.DeepClone();
            changed = true;
        }
        if (!changed) return null;
        games[relative] = local;
        var xml = EsdeGamelist.Write(games.Select(game => (game.Key, game.Value)));
        if (games.Count > 100_000 || xml.Length > EsdeGamelist.MaxBytes)
            throw new ApiError(413, "ES-DE gamelist limit exceeded");
        return xml;
    }

    private static bool KeepMedia(RomRow rom, JsonObject source, string kind, bool overwrite)
    {
        if (kind == "covers" && (source["artwork"]?.GetValue<string>() == "manual" || source["artworkMatch"] != null ||
            !overwrite && !string.IsNullOrWhiteSpace(rom.GameBoxartFileIds)))
            return true;
        return !overwrite && source["esde"]?["media"] is JsonArray media &&
            media.Any(file => file?["kind"]?.GetValue<string>() == kind);
    }

    internal async Task<EsdeWriteResult> ApplyEsdeOverlayAsync(RomRow rom, JsonObject? metadata,
        IReadOnlyList<EsdeAsset> media, IReadOnlySet<string> overwrite, CancellationToken ct)
    {
        _ = Sources;
        CheckMetadataPolicy();
        if (media.Any(asset => !asset.IsValid()) || media.DistinctBy(asset => asset.Kind).Count() != media.Count)
            throw new ApiError(400, "Invalid ES-DE media");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _stopping);
        await _overlayWrites.WaitAsync(linked.Token);
        try
        {
            return await WriteOverlayAsync(rom, metadata, media, overwrite, linked.Token);
        }
        catch (Exception error) when (EsdeIndex.SourceError(error))
        {
            throw new ApiError(503, "ES-DE overlay unavailable or unsafe");
        }
        finally
        {
            _overlayWrites.Release();
        }
    }

    private async Task<EsdeWriteResult> WriteOverlayAsync(RomRow rom, JsonObject? metadata,
        IReadOnlyList<EsdeAsset> media, IReadOnlySet<string> overwrite, CancellationToken ct)
    {
        var index = _snapshot.Esde ?? throw MetadataUnavailable();
        using var connection = Db.Open();
        var source = CheckOverlayRom(connection, rom);
        var (system, relative, stem) = index.WriteTarget(rom.FileId, source, metadata != null, media.Count != 0);
        var outputs = new List<EsdeOverlayStore.Output>();
        var writes = new Dictionary<string, EsdeOverlayStore.Output>(StringComparer.Ordinal);
        var skipped = new List<string>();
        try
        {
            if (metadata != null)
            {
                var list = index.Overlay.Open(EsdeOverlayStore.Lists, $"{system}/gamelist.xml");
                outputs.Add(list);
                var xml = UpdateOverlayList(list, relative, rom, source, metadata, overwrite.Contains("metadata"));
                if (xml == null) skipped.Add("metadata");
                else
                {
                    await list.StageAsync(xml, ct);
                    writes.Add("metadata", list);
                }
            }
            foreach (var asset in media)
            {
                ct.ThrowIfCancellationRequested();
                var replace = overwrite.Contains(asset.Kind);
                if (KeepMedia(rom, source, asset.Kind, replace))
                {
                    skipped.Add(asset.Kind);
                    continue;
                }
                var path = index.MediaTarget(rom.FileId, system, stem, asset);
                var file = index.Overlay.Open(EsdeOverlayStore.Media, path, asset.Kind);
                outputs.Add(file);
                if (file.Exists && !replace)
                {
                    skipped.Add(asset.Kind);
                    continue;
                }
                await file.StageAsync(asset.Content, ct);
                writes.Add(asset.Kind, file);
            }

            if (writes.Count != 0)
            {
                // Keep the SQLite writer reservation only across final checks and atomic renames.
                using var transaction = BeginScanWrite(connection, ct);
                CheckMetadataPolicy();
                CheckOverlayRom(connection, rom, transaction);
                foreach (var output in writes.Values) output.Validate();
                ct.ThrowIfCancellationRequested();
                foreach (var output in writes.Values) output.Commit();
                transaction.Commit();
            }
            return new EsdeWriteResult([.. writes.Keys], [.. skipped]);
        }
        finally
        {
            foreach (var output in outputs) output.Dispose();
        }
    }
}
