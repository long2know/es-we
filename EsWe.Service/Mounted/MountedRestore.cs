using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private static bool UsableSavedRom(RomRow rom, JsonObject source)
    {
        static bool Revision(JsonNode? node) =>
            node?.GetValue<string>() is { Length: 64 } value && value.All(char.IsAsciiHexDigitLower);

        if (source["path"]?.GetValue<string>() is not { } path) return false;
        var separator = path.IndexOf('/');
        if (separator <= 0 || ResolvePlatform(path[..separator]) != rom.Platform ||
            !IsRecognized(rom.Platform, Extension(path)) || FileId("roms", path) != rom.FileId ||
            !Revision(source["revision"])) return false;
        return source["playlist"] == null || source["playlist"] is JsonObject playlist &&
            Revision(playlist["revision"]) &&
            (playlist["inferred"] == null || playlist["inferred"]!.GetValueKind() is JsonValueKind.True or JsonValueKind.False);
    }

    private ScanSnapshot? RestoreSavedIndex(MountedSources roots, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var connection = Db.Open();
        // Hidden titles and grouped discs must still block ambiguous ES-DE stem matches.
        var saved = new List<(RomRow Rom, JsonObject Source)>();
        foreach (var rom in connection.Query<RomRow>("""
            SELECT id, file_id, platform, mounted_source FROM roms
            WHERE user_id IS NULL AND mounted_source IS NOT NULL
            """, buffered: false))
        {
            ct.ThrowIfCancellationRequested();
            JsonObject source;
            try
            {
                source = ReadSource(rom);
                if (source["available"]?.GetValue<bool>() != true) continue;
                if (!UsableSavedRom(rom, source)) return null;
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or IOException or InvalidOperationException)
            {
                return null;
            }
            saved.Add((rom, source));
        }
        ct.ThrowIfCancellationRequested();
        // A later invalid row can still force discovery. Only queue rescans once validation has finished.
        if (saved.Count == 0 || !BeginRestore()) return null;

        var esde = new EsdeIndex(Options);
        _overlayWrites.Wait(ct);
        try
        {
            esde.Scan(saved.Select(item => (item.Rom.FileId, item.Rom.Platform, item.Source)), ct);
        }
        finally
        {
            _overlayWrites.Release();
        }
        var warnings = new List<string>(esde.Warnings);
        var bios = DiscoverBios(roots.Bios, warnings, ct);
        var changes = new List<(RomRow Rom, string NextSource)>();
        foreach (var (rom, source) in saved)
        {
            ct.ThrowIfCancellationRequested();
            var local = esde.Lookup(MediaPath(source));
            if (JsonNode.DeepEquals(source["esde"], local)) continue;
            if (local == null) source.Remove("esde");
            else source["esde"] = local;
            changes.Add((rom, source.ToJsonString()));
        }

        // Do not reserve SQLite's writer on an unchanged restart or overwrite a concurrent edit.
        using var transaction = changes.Count == 0 ? null : BeginScanWrite(connection, ct);
        var now = Api.Now();
        foreach (var (rom, nextSource) in changes)
        {
            ct.ThrowIfCancellationRequested();
            var updated = connection.Execute("""
                UPDATE roms SET mounted_source = @NextSource, updated_at = max(updated_at + 1, @Now)
                WHERE id = @Id AND user_id IS NULL AND file_id = @FileId AND platform = @Platform
                    AND mounted_source = @MountedSource
                """, new { rom.Id, rom.FileId, rom.Platform, rom.MountedSource, NextSource = nextSource, Now = now }, transaction);
            if (updated != 1) throw new InvalidDataException("Mounted index changed during restore; retry the scan");
        }
        ct.ThrowIfCancellationRequested();
        roots.Roms.AssertAvailable();
        roots.Bios?.AssertAvailable();
        transaction?.Commit();

        var finished = ScanTime();
        return new ScanSnapshot
        {
            Bios = bios,
            Esde = esde,
            Warnings = warnings.Take(100).ToArray(),
            Started = _snapshot.Started,
            Finished = finished,
            Success = finished
        };
    }
}
