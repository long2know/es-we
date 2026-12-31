using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal static partial class Api
{
    internal static void MapActivity(RouteGroupBuilder api)
    {
        api.MapPost("/favorites", AddFavorite);
        api.MapDelete("/favorites/{romId}", RemoveFavorite);
        api.MapGet("/launch_records", GetLaunchRecords);
        api.MapPost("/launch_records", CreateLaunchRecord);
        api.MapDelete("/roms/{id}/launch_records", DeleteLaunchRecords);

        var collections = api.MapGroup("/collections");
        collections.MapGet("/for-rom/{romId}", CollectionsForRom);
        collections.MapPost("", (HttpContext c) => SaveCollection(c, null));
        collections.MapPatch("/{collectionId}", (HttpContext c, string collectionId) => SaveCollection(c, collectionId));
        collections.MapDelete("/{collectionId}", DeleteCollection);
        collections.MapPut("/{collectionId}/roms/{romId}", AddCollectionGame);
        collections.MapDelete("/{collectionId}/roms/{romId}", RemoveCollectionGame);
    }

    private static async ValueTask<IResult> AddFavorite(HttpContext c)
    {
        var input = new ActivityInput(c);
        var romId = await input.JsonString("romId");
        if (input.Error is { } error)
            return error;

        using var db = Open(c);
        var favorite = db.QuerySingleOrDefault<FavoriteRow>($"""
            INSERT INTO favorites (id, user_id, rom_id, created_at, updated_at)
            SELECT @Id, @UserId, r.id, @Now, @Now FROM roms r
            WHERE r.id = @RomId AND {Visible(c)}
            ON CONFLICT(user_id, rom_id) DO UPDATE SET
                status = 1,
                updated_at = CASE WHEN favorites.status = 1 THEN favorites.updated_at ELSE excluded.updated_at END
            RETURNING *
            """, new { Id = Id(), UserId = User(c).Id, OwnerId = OwnerId(c), RomId = romId, Now = Now() });
        return Results.Json(Wire(favorite ?? throw new ApiError(404, "ROM not found")));
    }

    private static IResult RemoveFavorite(HttpContext c, string romId)
    {
        using var db = Open(c);
        db.Execute("""
            UPDATE favorites SET status = 0, updated_at = @Now
            WHERE user_id = @UserId AND rom_id = @RomId AND status = 1
            """, new { UserId = User(c).Id, RomId = romId, Now = Now() });
        return JsonNull();
    }

    private static async ValueTask<IResult> CreateLaunchRecord(HttpContext c)
    {
        var input = new ActivityInput(c);
        var (core, romId) = await input.LaunchForm();
        if (input.Error is { } error)
            return error;

        var rom = RequireRom(c, romId);
        if (rom.MountedSource is not null &&
            JsonNode.Parse(rom.MountedSource)?["unsupportedReason"]?.GetValue<string>() is { Length: > 0 } reason)
            throw new ApiError(422, reason);

        using var db = Open(c);
        db.Execute("""
            INSERT INTO launch_records (id, user_id, rom_id, platform, core, created_at, updated_at)
            VALUES (@Id, @UserId, @RomId, @Platform, @Core, @Now, @Now)
            """, new { Id = Id(), UserId = User(c).Id, RomId = rom.Id, rom.Platform, Core = core, Now = Now() });
        return JsonNull();
    }

    private static IResult DeleteLaunchRecords(HttpContext c, string id)
    {
        using var db = Open(c);
        db.Execute("""
            UPDATE launch_records SET status = 0, updated_at = @Now
            WHERE user_id = @UserId AND rom_id = @RomId AND status = 1
            """, new { UserId = User(c).Id, RomId = id, Now = Now() });
        return JsonNull();
    }

    private static IResult GetLaunchRecords(HttpContext c)
    {
        var input = RomInput.Query(c);
        var page = input.Number("page", 1);
        // The HTTP route validates page_size but uses the controller's default pageSize.
        input.Number("page_size", 100);
        if (input.Failure is { } failure)
            return failure;
        try
        {
            return Results.Json(LaunchHistory(c, page, 100));
        }
        catch (SqliteException e) when (e.SqliteErrorCode == 20)
        {
            // A valid numeric page can still produce a non-integral SQLite OFFSET.
            throw new ApiError(500, "datatype mismatch");
        }
    }

    internal static JsonObject History(HttpContext c, int page = 1, int pageSize = 100) =>
        LaunchHistory(c, page, pageSize);

    private static JsonObject LaunchHistory(HttpContext c, double page, int pageSize)
    {
        var parameters = new
        {
            UserId = User(c).Id,
            OwnerId = OwnerId(c),
            Platforms = EnabledPlatforms(c),
            Size = pageSize,
            Offset = (page - 1) * pageSize
        };
        var scope = $"""
            FROM launch_records l JOIN roms r ON r.id = l.rom_id
            WHERE l.user_id = @UserId AND l.status = 1 AND {Visible(c)} AND r.platform IN @Platforms
            """;
        using var db = Open(c);
        var total = db.ExecuteScalar<int>($"SELECT count(DISTINCT l.rom_id) {scope}", parameters);
        // SQLite's single MAX selects the core from the most recent launch of each ROM.
        var rows = db.Query($"""
            SELECT l.core, count(l.id) AS count, l.rom_id AS id, max(l.created_at) AS last_launched,
                r.platform, r.file_id, r.file_name, r.game_boxart_file_ids, {ActivityGameName(c)},
                r.launchbox_game_id, r.libretro_game_id, r.mounted_source, r.raw_game_metadata,
                EXISTS (SELECT 1 FROM favorites f
                    WHERE f.user_id = @UserId AND f.rom_id = r.id AND f.status = 1) AS is_favorite
            {scope}
            GROUP BY l.rom_id, r.file_name, r.launchbox_game_id, r.libretro_game_id
            ORDER BY last_launched DESC LIMIT @Size OFFSET @Offset
            """, parameters);
        var roms = new JsonArray();
        foreach (object row in rows)
        {
            var rom = Wire(row);
            rom["isFavorite"] = rom["isFavorite"]!.GetValue<long>() != 0;
            roms.Add(rom);
        }
        return new JsonObject { ["pagination"] = RomPagination(page, pageSize, total), ["roms"] = roms };
    }

    private static string ActivityGameName(HttpContext c) => !Options(c).EnableSharedRomLibrary
        ? "r.game_name"
        : RomDisplayColumn("gameName", "game_name");
}
