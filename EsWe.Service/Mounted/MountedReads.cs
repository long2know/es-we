using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private const string ActiveMounted = """
        r.status = 1 AND r.user_id IS NULL AND r.mounted_source IS NOT NULL
        AND json_extract(r.mounted_source, '$.available') = 1
        """;

    private const string HiddenMounted = "status = 0 AND user_id IS NULL AND mounted_source IS NOT NULL";
    private const string SourceUnavailable = "Mounted source unavailable or unsafe; rescan required";
    private const string MissingPlaylist = "Mounted playlist not found";
    private const string MissingDisc = "Mounted playlist disc not found";

    private static RomRow? IndexedFile(SqliteConnection connection, string fileId, SqliteTransaction? transaction = null) =>
        connection.QuerySingleOrDefault<RomRow>($"""
            SELECT id, file_id, platform, mounted_source FROM roms r WHERE r.file_id = @FileId AND {ActiveMounted}
            """, new { FileId = fileId }, transaction);

    private static string MediaPath(JsonObject source) =>
        source["path"]?.GetValue<string>() ?? throw new ApiError(503, SourceUnavailable);

    private static string MediaRevision(JsonObject source) =>
        source["revision"]?.GetValue<string>() ?? throw new ApiError(503, SourceUnavailable);

    private static string MediaFileId(JsonObject source)
    {
        try
        {
            return FileId("roms", MediaPath(source));
        }
        catch (IOException)
        {
            throw new ApiError(503, SourceUnavailable);
        }
    }

    private MountedFile VerifyMedia(JsonObject media)
    {
        try
        {
            return Sources.Roms.Verify(MediaPath(media), MediaRevision(media));
        }
        catch (IOException)
        {
            throw new ApiError(503, SourceUnavailable);
        }
    }

    private static void AssertMember(SqliteConnection connection, string platform, JsonObject disc,
        SqliteTransaction? transaction = null)
    {
        var member = IndexedFile(connection, MediaFileId(disc), transaction);
        if (member == null || member.Platform != platform) throw new ApiError(404, MissingDisc);
        var current = ReadSource(member);
        if (current["unsupportedReason"] != null || MediaPath(current) != MediaPath(disc))
            throw new ApiError(404, MissingDisc);
        if (MediaRevision(current) != MediaRevision(disc))
            throw new ApiError(409, "Mounted playlist disc changed; rescan the mounted library");
    }

    private byte[] CurrentInferred(SqliteConnection connection, JsonObject source, SqliteTransaction? transaction = null)
    {
        var path = MediaPath(source);
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory) || path != $"{directory}/{Path.GetFileName(directory)}" ||
            source["playlist"]?["discs"] is not JsonArray discs)
            throw new ApiError(404, MissingPlaylist);
        foreach (var disc in discs) VerifyMedia(disc!.AsObject());
        string[]? names;
        try
        {
            names = InferDiskNames(Sources.Roms, directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ApiError(503, SourceUnavailable);
        }
        if (names == null || names.Length != discs.Count ||
            !names.Select(name => $"{directory}/{name}").SequenceEqual(discs.Select(disc => MediaPath(disc!.AsObject()))))
            throw new ApiError(409, "Mounted playlist changed; rescan the mounted library before loading");
        var platform = ResolvePlatform(path[..path.IndexOf('/')]);
        if (platform == null || !HasAmigaPlaylists(platform)) throw new ApiError(404, MissingPlaylist);
        foreach (var disc in discs) AssertMember(connection, platform, disc!.AsObject(), transaction);
        return Encoding.UTF8.GetBytes(string.Join('\n', names) + "\n");
    }

    private void AssertSourceRevision(SqliteConnection connection, JsonObject source, SqliteTransaction? transaction = null)
    {
        if (source["playlist"]?["inferred"]?.GetValue<bool>() == true)
        {
            CurrentInferred(connection, source, transaction);
            return;
        }
        VerifyMedia(source);
        if (source["playlist"]?["discs"] is JsonArray discs)
            foreach (var disc in discs) VerifyMedia(disc!.AsObject());
    }

    private static (JsonObject Source, JsonObject Disc) IndexedDisc(SqliteConnection connection, string id, int index, string revision)
    {
        var rom = connection.QuerySingleOrDefault<RomRow>($"""
            SELECT id, file_id, platform, mounted_source FROM roms r WHERE r.id = @Id AND {ActiveMounted}
            """, new { Id = id }) ?? throw new ApiError(404, MissingPlaylist);
        var source = ReadSource(rom);
        var amiga = HasAmigaPlaylists(rom.Platform);
        if ((!amiga && rom.Platform != "psx") || source["playlist"] is not JsonObject playlist ||
            source["unsupportedReason"] != null || !PlaylistPath(MediaPath(source)) || rom.FileId != MediaFileId(source))
            throw new ApiError(404, MissingPlaylist);
        if (MediaRevision(playlist) != revision)
            throw new ApiError(409, "Mounted playlist changed; reload the game before loading a disc");
        if (index < 1 || index > (amiga ? MaxFloppies : MaxChds) || playlist["discs"] is not JsonArray discs ||
            index > discs.Count || discs[index - 1] is not JsonObject disc ||
            !AcceptsDisc(amiga, Extension(MediaPath(disc)).ToLowerInvariant()))
            throw new ApiError(404, MissingDisc);
        AssertMember(connection, rom.Platform, disc);
        return (source, disc);
    }

    internal MountedFile Disc(string romId, int index, string revision)
    {
        _ = Sources;
        using var connection = Db.Open();
        var (source, disc) = IndexedDisc(connection, romId, index, revision);
        if (source["playlist"]?["inferred"]?.GetValue<bool>() == true) CurrentInferred(connection, source);
        else VerifyMedia(source);
        var file = VerifyMedia(disc);
        IndexedDisc(connection, romId, index, revision);
        return file;
    }

    private MountedFile EsdeMedia(SqliteConnection connection, string fileId)
    {
        static ApiError Missing() => new(404, "Mounted media not found");
        (EsdeIndex Index, JsonObject Source) RequireMedia()
        {
            var index = _snapshot.Esde ?? throw Missing();
            var id = index.RomId(fileId) ?? throw Missing();
            var rom = IndexedFile(connection, id) ?? throw Missing();
            var source = ReadSource(rom);
            if (MediaFileId(source) != id || !index.Matches(fileId, source)) throw Missing();
            return (index, source);
        }

        var (index, source) = RequireMedia();
        AssertSourceRevision(connection, source);
        var file = index.Resolve(fileId) ?? throw Missing();
        RequireMedia();
        return file;
    }

    internal MountedFile Gamelist(string system)
    {
        _ = Sources;
        var index = _snapshot.Esde ?? throw new ApiError(404, "Mounted gamelist not found");
        using var connection = Db.Open();
        var visible = connection.Query<string>($"""
            SELECT r.file_id FROM roms r WHERE {ActiveMounted} AND {Api.Ungrouped()}
                AND substr(json_extract(r.mounted_source, '$.path'), 1, length(@Prefix)) = @Prefix
            """, new { Prefix = system + "/" });
        return index.Gamelist(system, visible);
    }

    internal MountedFile Resolve(string fileId) => ResolveFile(fileId, playback: true);

    internal MountedFile ResolveMetadata(string fileId) => ResolveFile(fileId, playback: false);

    private MountedFile ResolveFile(string fileId, bool playback)
    {
        var roots = Sources;
        using var connection = Db.Open();
        if (fileId.StartsWith("mounted/esde/", StringComparison.Ordinal)) return EsdeMedia(connection, fileId);
        if (!Regex.IsMatch(fileId, @"^mounted/(?:roms|bios)/[a-f0-9]{64}\z"))
            throw new ApiError(400, "Invalid mounted file ID");
        if (fileId.StartsWith("mounted/bios/", StringComparison.Ordinal))
        {
            if (!_snapshot.Bios.Files.TryGetValue(fileId, out var bios)) throw new ApiError(404, "Mounted file not found");
            using var stream = bios.OpenRead();
            return bios;
        }
        var rom = IndexedFile(connection, fileId) ?? throw new ApiError(404, "Mounted file not found");
        var source = ReadSource(rom);
        if (MediaFileId(source) != fileId) throw new ApiError(404, "Mounted file not found");
        var relative = MediaPath(source);
        if (source["playlist"] is JsonObject playlist && playlist["inferred"]?.GetValue<bool>() == true)
        {
            var bytes = CurrentInferred(connection, source);
            IndexedDisc(connection, rom.Id, 1, MediaRevision(playlist));
            return new MountedFile(roots.Roms.PathFor(relative), MediaRevision(source), Content: bytes);
        }
        if (playback && source["unsupportedReason"]?.GetValue<string>() is { } reason &&
            (rom.Platform == "psx" && relative.EndsWith(".pbp", StringComparison.OrdinalIgnoreCase) ||
             PlatformRegistry.All.TryGetValue(rom.Platform, out var platform) && platform.OptInMount))
            throw new ApiError(422, reason);
        return VerifyMedia(source);
    }

    internal JsonArray HiddenGames()
    {
        _ = Sources;
        using var connection = Db.Open();
        var rows = connection.Query<(string Id, string Platform, string FileName, string? GameName, bool Available)>($"""
            SELECT id, platform, file_name,
                CASE WHEN nullif(trim(game_name), '') IS NOT NULL OR json_extract(mounted_source, '$.esde.metadata.gameName') IS NULL
                    OR (json_extract(mounted_source, '$.metadata') = 'manual'
                        AND json_extract(mounted_source, '$.manualMetadataFields') IS NULL)
                    OR 'gameName' IN (SELECT value FROM json_each(mounted_source, '$.manualMetadataFields'))
                THEN game_name ELSE json_extract(mounted_source, '$.esde.metadata.gameName') END AS displayed,
                json_extract(mounted_source, '$.available') = 1
            FROM roms WHERE {HiddenMounted} ORDER BY coalesce(displayed, file_name), id
            """);
        var result = new JsonArray();
        foreach (var row in rows)
            result.Add(new JsonObject
            {
                ["id"] = row.Id,
                ["platform"] = row.Platform,
                ["fileName"] = row.FileName,
                ["gameName"] = row.GameName,
                ["available"] = row.Available
            });
        return result;
    }

    internal void RestoreHidden(string id)
    {
        _ = Sources;
        using var connection = Db.Open();
        var rom = connection.QuerySingleOrDefault<RomRow>($"""
            SELECT file_id, mounted_source FROM roms WHERE id = @Id AND {HiddenMounted}
            """, new { Id = id }) ?? throw new ApiError(404, "Hidden mounted ROM not found");
        var source = ReadSource(rom);
        if (source["available"]?.GetValue<bool>() != true)
            throw new ApiError(409, "Hidden mounted ROM is unavailable in the index; rescan required");
        if (MediaFileId(source) != rom.FileId) throw new ApiError(503, SourceUnavailable);
        AssertSourceRevision(connection, source);
        var changed = connection.Execute($"""
            UPDATE roms SET status = 1, updated_at = max(updated_at + 1, @Now)
            WHERE id = @Id AND {HiddenMounted} AND file_id = @FileId
                AND json_extract(mounted_source, '$.available') = 1
                AND json_extract(mounted_source, '$.path') = @Path
                AND json_extract(mounted_source, '$.revision') = @Revision
                AND json_extract(mounted_source, '$.playlist.revision') IS @Playlist
            """, new
        {
            Id = id,
            rom.FileId,
            Path = MediaPath(source),
            Revision = MediaRevision(source),
            Playlist = source["playlist"]?["revision"]?.GetValue<string>(),
            Now = Api.Now()
        });
        if (changed != 1) throw new ApiError(409, "Hidden mounted ROM changed; reload the hidden games list");
    }
}
