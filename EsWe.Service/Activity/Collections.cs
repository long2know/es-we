using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal static partial class Api
{
    private static string CollectionUserId(HttpContext c)
    {
        c.Response.Headers.CacheControl = "private, no-store";
        return User(c).Id;
    }

    private static JsonObject RequireCollection(SqliteConnection db, string userId, string collectionId)
    {
        object? row = db.QuerySingleOrDefault("""
            SELECT id, name FROM game_collections
            WHERE user_id = @UserId AND id = @CollectionId AND status = 1
            """, new { UserId = userId, CollectionId = collectionId });
        return Wire(row ?? throw new ApiError(404, "Collection not found"));
    }

    internal static JsonArray Collections(HttpContext c)
    {
        var userId = CollectionUserId(c);
        using var db = Open(c);
        var rows = db.Query($"""
            SELECT g.id, g.name, count(r.id) AS total FROM game_collections g
            LEFT JOIN game_collection_roms m ON m.collection_id = g.id
            LEFT JOIN roms r ON r.id = m.rom_id AND {Visible(c)}
            WHERE g.user_id = @UserId AND g.status = 1
            GROUP BY g.id ORDER BY g.name_key
            """, new { UserId = userId, OwnerId = OwnerId(c) });
        return new JsonArray(rows.Select(Wire).ToArray());
    }

    internal static JsonObject CollectionGames(HttpContext c, string id, int page)
    {
        const int size = 100;
        var userId = CollectionUserId(c);
        using var db = Open(c);
        var collection = RequireCollection(db, userId, id);
        var scope = $"""
            FROM game_collection_roms m JOIN roms r ON r.id = m.rom_id AND {Visible(c)}
            WHERE m.collection_id = @CollectionId
            """;
        var ownerId = OwnerId(c);
        var total = db.ExecuteScalar<int>($"SELECT count(*) {scope}", new { CollectionId = id, OwnerId = ownerId });
        page = Math.Clamp(page, 1, Math.Max(1, (total + size - 1) / size));
        var rows = db.Query($"""
            SELECT r.file_name, r.game_boxart_file_ids, {ActivityGameName(c)},
                r.id, r.mounted_source, r.platform, r.raw_game_metadata
            {scope}
            ORDER BY lower(r.file_name), r.id LIMIT @Size OFFSET @Offset
            """, new { CollectionId = id, OwnerId = ownerId, Size = size, Offset = (page - 1) * size });
        return new JsonObject
        {
            ["collection"] = collection,
            ["pagination"] = RomPagination(page, size, total),
            ["roms"] = new JsonArray(rows.Select(CollectionCard).ToArray())
        };
    }

    private static JsonObject CollectionCard(object row)
    {
        // Cards only need display media, never the mounted path, file ID or full provider record.
        var rom = Wire(row);
        if (rom["mountedSource"] is JsonObject source && source["esde"]?["media"] is { } media)
        {
            var display = new JsonObject();
            if (source.TryGetPropertyValue("artwork", out var artwork))
                display["artwork"] = artwork?.DeepClone();
            display["esde"] = new JsonObject { ["media"] = media.DeepClone() };
            rom["mountedSource"] = display;
        }
        else
            rom["mountedSource"] = rom["mountedSource"] is not null;

        var libretro = new JsonObject();
        if (rom["rawGameMetadata"] is JsonObject raw && raw["libretro"] is JsonObject provider)
        {
            if (provider.TryGetPropertyValue("name", out var name))
                libretro["name"] = name?.DeepClone();
            if (provider.TryGetPropertyValue("platform", out var platform))
                libretro["platform"] = platform?.DeepClone();
        }
        rom["rawGameMetadata"] = new JsonObject { ["libretro"] = libretro };
        return rom;
    }

    private static IResult CollectionsForRom(HttpContext c, string romId)
    {
        var userId = CollectionUserId(c);
        RequireRom(c, romId);
        using var db = Open(c);
        var rows = db.Query("""
            SELECT g.id, g.name, m.rom_id AS includes_game FROM game_collections g
            LEFT JOIN game_collection_roms m ON m.collection_id = g.id AND m.rom_id = @RomId
            WHERE g.user_id = @UserId AND g.status = 1 ORDER BY g.name_key
            """, new { UserId = userId, RomId = romId });
        var collections = new JsonArray();
        foreach (object row in rows)
        {
            var collection = Wire(row);
            collection["includesGame"] = collection["includesGame"] is not null;
            collections.Add(collection);
        }
        return Results.Json(collections);
    }

    private static async ValueTask<IResult> SaveCollection(HttpContext c, string? collectionId)
    {
        var userId = CollectionUserId(c);
        var input = new ActivityInput(c);
        var name = await input.JsonString("name");
        if (input.Error is { } error)
            return error;

        var command = collectionId is null
            ? """
                INSERT INTO game_collections (id, name, name_key, user_id, created_at, updated_at)
                VALUES (@Id, @Name, @NameKey, @UserId, @Now, @Now)
                ON CONFLICT DO NOTHING RETURNING id, name
                """
            : """
                UPDATE OR IGNORE game_collections SET name = @Name, name_key = @NameKey, updated_at = @Now
                WHERE id = @Id AND user_id = @UserId AND status = 1 RETURNING id, name
                """;
        using var db = Open(c);
        object? row = db.QuerySingleOrDefault(command, new
        {
            Id = collectionId ?? Id(),
            Name = name,
            NameKey = ActivityInput.NameKey(name),
            UserId = userId,
            Now = Now()
        });
        if (row is not null)
            return Results.Json(Wire(row), statusCode: collectionId is null ? 201 : 200);
        if (collectionId is not null)
            RequireCollection(db, userId, collectionId);
        return Results.Json(new { code = "duplicateName" }, statusCode: 409);
    }

    private static IResult DeleteCollection(HttpContext c, string collectionId)
    {
        var userId = CollectionUserId(c);
        using var db = Open(c);
        if (db.Execute("""
            UPDATE game_collections SET status = 0, updated_at = @Now
            WHERE id = @CollectionId AND user_id = @UserId AND status = 1
            """, new { UserId = userId, CollectionId = collectionId, Now = Now() }) == 0)
            throw new ApiError(404, "Collection not found");
        return JsonNull();
    }

    private static IResult AddCollectionGame(HttpContext c, string collectionId, string romId)
    {
        var userId = CollectionUserId(c);
        using var db = Open(c);
        var added = db.Execute($"""
            INSERT INTO game_collection_roms (collection_id, rom_id)
            SELECT g.id, r.id FROM game_collections g JOIN roms r ON r.id = @RomId AND {Visible(c)}
            WHERE g.id = @CollectionId AND g.user_id = @UserId AND g.status = 1
            ON CONFLICT DO NOTHING
            """, new { UserId = userId, OwnerId = OwnerId(c), CollectionId = collectionId, RomId = romId });
        if (added == 0)
        {
            // A duplicate is a success only if both records are still accessible.
            RequireCollection(db, userId, collectionId);
            RequireRom(c, romId);
        }
        return JsonNull();
    }

    private static IResult RemoveCollectionGame(HttpContext c, string collectionId, string romId)
    {
        var userId = CollectionUserId(c);
        using var db = Open(c);
        // A previously known member may no longer be visible.
        var removed = db.Execute("""
            DELETE FROM game_collection_roms WHERE collection_id = @CollectionId AND rom_id = @RomId
                AND EXISTS (SELECT 1 FROM game_collections
                    WHERE id = @CollectionId AND user_id = @UserId AND status = 1)
            """, new { UserId = userId, CollectionId = collectionId, RomId = romId });
        if (removed == 0)
            RequireCollection(db, userId, collectionId);
        return JsonNull();
    }
}
