using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private sealed record ScanItem(string Platform, JsonObject Source, long Size)
    {
        internal string Relative => Source["path"]!.GetValue<string>();
        internal string Revision => Source["revision"]!.GetValue<string>();
        internal string FileName => Relative[(Relative.IndexOf('/') + 1)..];
    }

    private sealed record ScanProgress(string Phase, int? Processed = null, int? Total = null);

    private sealed record ScanSnapshot
    {
        internal BiosIndex Bios { get; init; } = new();
        internal EsdeIndex? Esde { get; init; }
        internal Dictionary<string, bool> FloppyZips { get; init; } = [];
        internal string[] Warnings { get; init; } = [];
        internal ScanProgress? Progress { get; init; }
        internal bool Running => Progress != null;
        internal bool Restoring { get; init; }
        internal string? Error { get; init; }
        internal string? Started { get; init; }
        internal string? Finished { get; init; }
        internal string? Success { get; init; }
    }

    private volatile ScanSnapshot _snapshot = new();

    private void ReportScanProgress(string phase, int? processed = null, int? total = null)
    {
        lock (_work) _snapshot = _snapshot with { Progress = new(phase, processed, total) };
    }

    private static JsonObject NewSource(string relative, string revision, string metadata) => new()
    {
        ["artwork"] = metadata,
        ["available"] = true,
        ["metadata"] = metadata,
        ["path"] = relative,
        ["revision"] = revision
    };

    private static Dictionary<string, ScanItem> DiscoverRoms(MountedRoot root, string metadata, CancellationToken ct)
    {
        var discovered = new Dictionary<string, ScanItem>(StringComparer.Ordinal);
        foreach (var relative in root.Walk(true, ct))
        {
            var platform = ResolvePlatform(relative[..relative.IndexOf('/')])!;
            var ext = Extension(relative);
            if (!GetFormat(platform, ext, out var reason)) continue;
            var definition = PlatformRegistry.All[platform];
            using var stream = root.Open(relative);
            var stat = MountedFs.Stat(stream);
            var source = NewSource(relative, stat.Revision, definition.OptInMount ? "disabled" : metadata);
            if (platform == "psx" && ext.Equals(".pbp", StringComparison.OrdinalIgnoreCase))
            {
                reason = MountedPbp.Inspect(stream, stat.Size, source);
                if (MountedFs.Stat(stream) != stat)
                    throw new IOException("Mounted PlayStation PBP changed during scan; retry the scan");
            }
            else if (reason == null && definition.OptInMount && ext.Equals(".zip", StringComparison.OrdinalIgnoreCase))
            {
                if (!SinglePayloadZip(stream, stat.Size, definition))
                    reason = "Use a safe ZIP containing one supported game, up to 100 MiB. Disc images, playlists and nested archives are not supported.";
                if (MountedFs.Stat(stream) != stat)
                    throw new IOException("Mounted ZIP changed during scan; retry the scan");
            }
            if (reason != null) source["unsupportedReason"] = reason;
            discovered.Add(FileId("roms", relative), new ScanItem(platform, source, stat.Size));
        }
        return discovered;
    }

    private EsdeIndex ScanEsde(IEnumerable<(string FileId, string Platform, JsonObject Source)> games, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ReportScanProgress("media");
        var esde = new EsdeIndex(Options);
        _overlayWrites.Wait(ct);
        try
        {
            esde.Scan(games, ct, (processed, total) => ReportScanProgress("media", processed, total));
            return esde;
        }
        finally
        {
            _overlayWrites.Release();
        }
    }

    private ScanSnapshot PerformScan(MountedSources roots, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ReportScanProgress("roms");
        var discovered = DiscoverRoms(roots.Roms, AutomaticMetadataEnabled ? "pending" : "disabled", ct);
        ReportScanProgress("playlists");
        var zips = InspectPlaylists(roots.Roms, discovered, _snapshot.FloppyZips, ct);
        var esde = ScanEsde(discovered.Select(pair => (pair.Key, pair.Value.Platform, pair.Value.Source)), ct);
        foreach (var item in discovered.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (esde.Lookup(item.Relative) is { } local) item.Source["esde"] = local;
        }
        var warnings = new List<string>(esde.Warnings);
        ReportScanProgress("bios");
        var bios = DiscoverBios(roots.Bios, warnings, ct);
        var next = new ScanSnapshot
        {
            Bios = bios,
            Esde = esde,
            FloppyZips = zips,
            Started = _snapshot.Started,
            Warnings = warnings.Take(100).ToArray()
        };
        ReportScanProgress("saving");
        Reconcile(roots, discovered, ct);
        var finished = ScanTime();
        return next with { Success = finished, Finished = finished };
    }

    private static readonly string[] ScannedFields =
        ["available", "esde", "groupedBy", "pbpEndPatch", "playlist", "playlistIssue", "revision", "unsupportedReason"];

    private const string ResetAutomaticMetadata = """
        game_boxart_file_ids = NULL, game_description = NULL, game_developer = NULL, game_genres = NULL,
        game_name = NULL, game_players = NULL, game_publisher = NULL, game_rating = NULL,
        game_release_date = NULL, game_release_year = NULL, game_thumbnail_file_ids = NULL,
        launchbox_game_id = NULL, libretro_game_id = NULL, raw_game_metadata = NULL,
        """;

    private static JsonObject ReadSource(RomRow rom) =>
        JsonNode.Parse(rom.MountedSource!) as JsonObject ?? throw new InvalidDataException("Invalid mounted source record");

    private static SqliteTransaction BeginScanWrite(SqliteConnection connection, CancellationToken ct)
    {
        // SQLite waits synchronously for a writer. Keep its normal timeout, but check cancellation between waits.
        var timeout = connection.DefaultTimeout;
        var deadline = Environment.TickCount64 + timeout * 1000L;
        try
        {
            connection.DefaultTimeout = 1;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return connection.BeginTransaction();
                }
                catch (SqliteException error) when (error.SqliteErrorCode is 5 or 6 && Environment.TickCount64 < deadline) { }
            }
        }
        finally
        {
            connection.DefaultTimeout = timeout;
        }
    }

    private void Reconcile(MountedSources roots, Dictionary<string, ScanItem> discovered, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        roots.Roms.AssertAvailable();
        roots.Bios?.AssertAvailable();
        using var connection = Db.Open();
        using var transaction = BeginScanWrite(connection, ct);
        ct.ThrowIfCancellationRequested();
        var existing = new Dictionary<string, RomRow>(StringComparer.Ordinal);
        foreach (var rom in connection.Query<RomRow>("""
            SELECT id, file_id, platform, mounted_source FROM roms
            WHERE user_id IS NULL AND mounted_source IS NOT NULL
            """, transaction: transaction, buffered: false))
        {
            ct.ThrowIfCancellationRequested();
            existing.Add(rom.FileId, rom);
        }
        var now = Api.Now();
        foreach (var (fileId, item) in discovered)
        {
            ct.ThrowIfCancellationRequested();
            if (!existing.Remove(fileId, out var rom))
            {
                connection.Execute("""
                    INSERT INTO roms (id, created_at, updated_at, file_id, file_name, mounted_source, platform, user_id)
                    VALUES (@Id, @Now, @Now, @FileId, @FileName, @Source, @Platform, NULL)
                    ON CONFLICT(file_id) WHERE user_id IS NULL DO NOTHING
                    """, new
                {
                    Id = Api.Id(),
                    Now = now,
                    FileId = fileId,
                    item.FileName,
                    Source = item.Source.ToJsonString(),
                    item.Platform
                }, transaction);
                continue;
            }
            var previous = ReadSource(rom);
            if (rom.Platform == item.Platform && ScannedFields.All(key => JsonNode.DeepEquals(previous[key], item.Source[key])))
                continue;
            var reclassified = rom.Platform == "pcengine" && LegacyPcEngineAlias(item.Platform);
            var replaced = reclassified || previous["revision"]?.GetValue<string>() != item.Revision;
            var reset = replaced && previous["metadata"]?.GetValue<string>() != "manual";
            if (!reset)
            {
                var stale = previous["unsupportedReason"] != null && item.Source["unsupportedReason"] == null &&
                    item.Source["playlist"] == null && previous["identification"]?["mode"]?.GetValue<string>() == "name-only" &&
                    !(item.Platform == "psx" && item.Relative.EndsWith(".pbp", StringComparison.OrdinalIgnoreCase));
                if (replaced || stale) previous.Remove("identification");
                foreach (var key in ScannedFields)
                {
                    if (item.Source[key] is { } value) previous[key] = value.DeepClone();
                    else previous.Remove(key);
                }
            }
            connection.Execute($"""
                UPDATE roms SET {(reset ? ResetAutomaticMetadata : "")}
                    mounted_source = @Source, platform = @Platform, updated_at = max(updated_at + 1, @Now)
                WHERE id = @Id
                """, new { rom.Id, Source = (reset ? item.Source : previous).ToJsonString(), item.Platform, Now = now }, transaction);
        }

        foreach (var rom in existing.Values)
        {
            ct.ThrowIfCancellationRequested();
            var source = ReadSource(rom);
            if (source["available"]?.GetValue<bool>() != true) continue;
            source["available"] = false;
            source.Remove("esde");
            connection.Execute("""
                UPDATE roms SET mounted_source = @Source, updated_at = max(updated_at + 1, @Now) WHERE id = @Id
                """, new { rom.Id, Source = source.ToJsonString(), Now = now }, transaction);
        }
        // Do not publish even a partial reconciliation if a mount disappeared
        // while the database writer was busy or the scan was canceled.
        roots.Roms.AssertAvailable();
        roots.Bios?.AssertAvailable();
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
    }
}
