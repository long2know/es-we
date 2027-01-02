using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal static partial class Api
{
    internal static void MapSaves(RouteGroupBuilder api)
    {
        api.MapGet("/states", (HttpContext c) => ListStates(c));
        api.MapPost("/states", CreateStateAsync);
        api.MapDelete("/states/{id}", DeleteState);
        api.MapGet("/roms/{id}/states", (HttpContext c, string id) => ListStates(c, id));
        api.MapGet("/roms/{id}/in-game-save", InGameSaveAsync);
        api.MapPut("/roms/{id}/in-game-save", InGameSaveAsync);
    }

    private static bool ValidSaveRevision(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);

    // Bind the final database operation to the same visible media checked before file I/O.
    private static string CurrentSaveRom(HttpContext c) => $"""
        {Visible(c)} AND r.id = @RomId AND r.file_id = @RomFileId
        AND r.file_name = @FileName AND r.platform = @Platform
        AND json_extract(r.mounted_source, '$.revision') IS @Revision
        """;

    private static IResult ListStates(HttpContext c, string? romId = null)
    {
        var query = c.Request.Query;
        if (romId is null && (!query.Keys.Contains("rom", StringComparer.Ordinal) || query["rom"].Count != 1))
            return InvalidField("rom");
        var type = query.Keys.Contains("type", StringComparer.Ordinal) ? query["type"].ToString() : null;
        if (romId is not null)
            type ??= "manual";
        if (type is not ("manual" or "auto"))
            return InvalidField("type");

        // A user's saved snapshots remain available to manage even after a rescan or deletion.
        romId ??= query["rom"].ToString();
        using var db = Open(c);
        var condition = romId.Length == 0 ? "" : "AND rom_id = @RomId";
        var states = db.Query<StateRow>($"""
            SELECT * FROM states WHERE user_id = @UserId AND status = 1 AND type = @Type
                {condition}
            ORDER BY created_at DESC, rowid DESC
            """, new { UserId = User(c).Id, RomId = romId, Type = type });
        return Results.Json(states.Select(Wire));
    }

    private static bool BlocksResume(JsonNode? source) =>
        source?["unsupportedReason"] is not null || source?["playlistIssue"] is not null;

    private static int? DiscCount(JsonNode? playlist) =>
        playlist is null ? null : (playlist["discs"] as JsonArray)?.Count ?? 0;

    // Both the playback parameters and the page columns must select the same newest state before client checks.
    private static string LatestResumeState(string prefix) => $"""
        WHERE s.user_id = @UserId AND s.rom_id = {prefix}RomId AND s.status = 1 AND s.core = {prefix}Core
          AND CASE WHEN {prefix}Discs IS NULL THEN s.type = 'manual'
                   WHEN json_valid(s.playlist) THEN json_extract(s.playlist, '$.revision') = {prefix}Revision
                       AND json_type(s.playlist, '$.disc') = 'integer'
                       AND json_extract(s.playlist, '$.disc') BETWEEN 1 AND {prefix}Discs
              END
        ORDER BY s.created_at DESC, s.rowid DESC LIMIT 1
        """;

    internal static JsonObject? ResumeState(HttpContext c, RomRow rom, string core)
    {
        var source = rom.MountedSource is null ? null : JsonNode.Parse(rom.MountedSource);
        if (BlocksResume(source))
            return null;
        var playlist = source?["playlist"];
        using var db = Open(c);
        var state = db.QuerySingleOrDefault<StateRow>($"SELECT s.* FROM states s {LatestResumeState("@")}", new
        {
            UserId = User(c).Id,
            RomId = rom.Id,
            Core = core,
            Revision = playlist?["revision"]?.GetValue<string>(),
            Discs = DiscCount(playlist)
        });
        return state is null ? null : Wire(state);
    }

    private static JsonArray WithResumeHints(HttpContext c, SqliteConnection db, JsonArray roms)
    {
        var userId = User(c).Id;
        if (userId.Length == 0) return roms;
        var page = new List<object>();
        for (var index = 0; index < roms.Count; index++)
        {
            var rom = roms[index]!;
            var platform = rom["platform"]!.GetValue<string>();
            var cores = Cores(platform);
            var source = rom["mountedSource"];
            if (cores.Length == 0 || BlocksResume(source) ||
                source is not null && source["available"]?.GetValueKind() != JsonValueKind.True)
                continue;
            var playlist = source?["playlist"];
            page.Add(new
            {
                index, id = rom["id"], platform, cores, core = PlatformCore(c, platform, cores),
                revision = playlist?["revision"], discs = DiscCount(playlist)
            });
        }
        if (page.Count == 0) return roms;

        // Batch only the displayed rows. Return positions, never state IDs, file names or thumbnails.
        var positions = db.Query<int>($"""
            WITH games AS (
                SELECT json_extract(p.value, '$.index') AS position, json_extract(p.value, '$.id') AS RomId,
                    json_extract(p.value, '$.platform') AS platform, json_extract(p.value, '$.revision') AS Revision,
                    json_extract(p.value, '$.discs') AS Discs, coalesce(pref.core, json_extract(p.value, '$.core')) AS Core
                FROM json_each(@Page) p
                LEFT JOIN rom_core_preferences pref
                    ON pref.user_id = @UserId AND pref.rom_id = json_extract(p.value, '$.id') AND pref.status = 1
                    AND pref.core IN (SELECT value FROM json_each(p.value, '$.cores'))
            )
            SELECT position FROM games game
            WHERE game.Core NOT IN ('virtualjaguar', 'vice_xvic') AND (
                SELECT s.platform = game.platform AND typeof(s.file_id) = 'text' AND trim(s.file_id, @Whitespace) <> ''
                    AND s.type IN ('manual', 'auto')
                    AND (game.Discs IS NOT NULL OR s.playlist IS NULL OR trim(s.playlist, @Whitespace) IN ('', 'null'))
                FROM states s {LatestResumeState("game.")}
            )
            """, new
        {
            UserId = userId,
            Page = JsonSerializer.Serialize(page),
            // String.prototype.trim in getCompatibleSnapshot checks more than SQLite's default ASCII space.
            Whitespace = " \t\n\v\f\r\u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006" +
                "\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff"
        });
        foreach (var index in positions)
            roms[index]!["canResume"] = true;
        return roms;
    }

    internal static JsonArray RecentlySaved(HttpContext c, int limit)
    {
        var roms = new JsonArray();
        using var db = Open(c);
        var rows = db.Query<RomRow>($"""
            SELECT r.* FROM roms r
            JOIN states s ON s.rom_id = r.id AND s.user_id = @UserId AND s.status = 1
            WHERE {Visible(c)} AND r.platform IN @Platforms
            GROUP BY r.id ORDER BY max(s.created_at) DESC, max(s.rowid) DESC LIMIT @Limit
            """, new { OwnerId = OwnerId(c), UserId = User(c).Id, Platforms = EnabledPlatforms(c), Limit = limit });
        foreach (var row in rows)
        {
            var displayed = DisplayRom(c, row);
            var recent = new JsonObject();
            foreach (var key in new[] { "createdAt", "fileId", "fileName", "gameBoxartFileIds", "gameName", "id",
                         "launchboxGameId", "libretroGameId", "mountedSource", "platform", "rawGameMetadata" })
                recent[key] = displayed[key]?.DeepClone();
            recent["isFavorite"] = displayed["isFavorite"]!.GetValue<long>() != 0;
            roms.Add(recent);
        }
        return roms;
    }

    private static string? StatePlaylist(HttpContext c, RomRow rom, JsonNode? source, string core,
        int? disc, string? revision)
    {
        var expectedCore = rom.Platform switch
        {
            "amiga" or "amiga600" or "amiga1200" or "amigacd32" => "puae",
            "psx" => "pcsx_rearmed",
            _ => null
        };
        if (disc > 8 && expectedCore != "puae")
            throw new ApiError(400, "Disc number exceeds the platform limit");

        var playlist = source?["playlist"];
        if (playlist is null && source?["playlistIssue"] is null)
        {
            if (disc is null && revision is null)
                return null;
            if (disc is null || revision is null)
                throw new ApiError(400, "Disc metadata is only accepted for mounted playlists");
        }
        if (source?["playlistIssue"] is not null || playlist is null || disc is null || revision is null ||
            playlist["revision"]?.GetValue<string>() != revision ||
            playlist["discs"] is not JsonArray discs || disc > discs.Count)
            throw new ApiError(409, "This save does not match the mounted playlist; reload the game");
        if (core != expectedCore)
            throw new ApiError(409, "This save requires the correct emulator for the mounted playlist");

        var library = c.RequestServices.GetRequiredService<MountedLibrary>();
        using var media = library.Disc(rom.Id, disc.Value, revision).OpenRead();
        return JsonSerializer.Serialize(new { disc, revision });
    }

    private static async Task<IResult> CreateStateAsync(HttpContext c, CancellationToken ct)
    {
        var userId = User(c).Id;
        if (!c.Request.HasFormContentType)
            return InvalidField("core");
        var form = await c.Request.ReadFormAsync(ct);
        var fields = form.ToDictionary(StringComparer.Ordinal);
        if (fields.GetValueOrDefault("core") is not [string core])
            return InvalidField("core");
        if (fields.GetValueOrDefault("rom") is not [string romId])
            return InvalidField("rom");
        var type = fields.GetValueOrDefault("type").ToString();
        if (type is not ("auto" or "manual"))
            return InvalidField("type");
        if (form.Files.GetFiles("state") is not [{ Name: "state" } file] || form.ContainsKey("state"))
            return InvalidField("state");
        if (form.Files.GetFiles("thumbnail") is not [{ Name: "thumbnail" } thumbnail] || form.ContainsKey("thumbnail"))
            return InvalidField("thumbnail");
        foreach (var part in form.Files)
            if (part.Name is "core" or "disc" or "playlistRevision" or "rom" or "type")
                return InvalidField(part.Name);

        int? disc = null;
        if (fields.TryGetValue("disc", out var input))
        {
            if (input is not [string text] || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                || number is < 1 or > 20 || text != number.ToString(CultureInfo.InvariantCulture))
                return InvalidField("disc");
            disc = number;
        }
        var playlistRevision = fields.TryGetValue("playlistRevision", out var value) ? value.ToString() : null;
        if (playlistRevision is not null && !ValidSaveRevision(playlistRevision))
            return InvalidField("playlistRevision");

        var rom = RequireRom(c, romId);
        var source = rom.MountedSource is null ? null : JsonNode.Parse(rom.MountedSource);
        var playlist = StatePlaylist(c, rom, source, core, disc, playlistRevision);
        var options = Options(c);
        if (userId.Contains('/') || rom.Platform.Contains('/') || rom.Id.Contains('/'))
            throw new ApiError(400, "Invalid or read-only storage ID");
        var path = $"states/{userId}/{rom.Platform}/{rom.Id}/{Id()}";
        var fileId = path + ".state";
        var thumbnailFileId = path + ".png";
        StateRow state;
        IEnumerable<(string FileId, string ThumbnailFileId)> expired = [];
        try
        {
            await using (var data = file.OpenReadStream())
                await Storage.PutAsync(options, fileId, data, ct);
            await using (var data = thumbnail.OpenReadStream())
                await Storage.PutAsync(options, thumbnailFileId, data, ct);

            ct.ThrowIfCancellationRequested();
            using var db = Open(c);
            using var transaction = db.BeginTransaction();
            var now = Now();
            state = db.QuerySingleOrDefault<StateRow>($"""
                INSERT INTO states (id, created_at, updated_at, user_id, rom_id, platform, core, type,
                                    file_id, thumbnail_file_id, playlist)
                SELECT @Id, @Now, @Now, @UserId, r.id, r.platform, @Core, @Type, @FileId, @ThumbnailFileId, @Playlist
                FROM roms r WHERE {CurrentSaveRom(c)}
                    AND json_extract(r.mounted_source, '$.playlist.revision') IS @PlaylistRevision
                    AND json_extract(r.mounted_source, '$.playlistIssue') IS NULL
                RETURNING *
                """, new
            {
                Id = Id(),
                Now = now,
                UserId = userId,
                OwnerId = OwnerId(c),
                RomId = rom.Id,
                RomFileId = rom.FileId,
                rom.FileName,
                rom.Platform,
                Revision = source?["revision"]?.GetValue<string>(),
                Core = core,
                Type = type,
                FileId = fileId,
                ThumbnailFileId = thumbnailFileId,
                Playlist = playlist,
                PlaylistRevision = playlistRevision
            }, transaction) ?? throw ChangedSaveRom();

            if (type == "auto")
            {
                var limit = options.MaxAutoStatesPerRom > 0 ? options.MaxAutoStatesPerRom : 20;
                expired = db.Query<(string, string)>("""
                    UPDATE states SET status = 0, updated_at = @Now WHERE rowid IN (
                        SELECT rowid FROM states WHERE user_id = @UserId AND rom_id = @RomId
                            AND status = 1 AND type = 'auto'
                        ORDER BY created_at DESC, rowid DESC LIMIT -1 OFFSET @Limit
                    ) RETURNING file_id, thumbnail_file_id
                    """, new { UserId = userId, RomId = rom.Id, Now = now, Limit = limit }, transaction);
            }
            transaction.Commit();
        }
        catch
        {
            DeleteStateFiles(c, userId, [(fileId, thumbnailFileId)]);
            throw;
        }
        DeleteStateFiles(c, userId, expired);
        return Results.Json(Wire(state));
    }

    private static IResult DeleteState(HttpContext c, string id)
    {
        var userId = User(c).Id;
        using var db = Open(c);
        using var transaction = db.BeginTransaction();
        var files = db.Query<(string, string)>("""
            UPDATE states SET status = 0, updated_at = @Now WHERE user_id = @UserId AND id = @Id
            RETURNING file_id, thumbnail_file_id
            """, new { UserId = userId, Id = id, Now = Now() }, transaction);
        transaction.Commit();
        DeleteStateFiles(c, userId, files);
        return JsonNull();
    }

    private static void DeleteStateFiles(HttpContext c, string userId, IEnumerable<(string, string)> files)
    {
        var options = Options(c);
        foreach (var (state, thumbnail) in files)
        {
            foreach (var file in new[] { state, thumbnail })
            {
                if (!file.StartsWith($"states/{userId}/", StringComparison.Ordinal))
                    continue;
                try
                {
                    Storage.Delete(options, file);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ApiError)
                {
                    c.RequestServices.GetService<ILogger<StateRow>>()?.LogWarning("Unable to remove a saved state file");
                }
            }
        }
    }
}
