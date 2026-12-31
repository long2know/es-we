namespace EsWe.Tests;

public sealed class Activity
{
    [Fact]
    public async Task SharedGamesKeepFavoritesAndGroupedLaunchHistoryPerAccount()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        var id = (await owner.UploadRom()).Text("id");
        var item = new { romId = id };
        var launch = $"roms/{id}/launch_records";
        await reader.Invalid("POST", "favorites", new { romId = "" }, "romId");
        await other.Error("POST", "favorites", 404, "ROM not found", item);
        var favorite = await reader.Api("POST", "favorites", item);
        favorite.Fields("id", "userId", "romId", "status", "createdAt", "updatedAt");
        Assert.Equal("shared", favorite.Text("userId"));
        Assert.Equal(id, favorite.Text("romId"));
        Assert.Equal(1, favorite.GetProperty("status").GetInt32());
        (await reader.Api("POST", "favorites", item)).Is(favorite);
        Assert.Equal(1, (await reader.Get("roms/search?query=Pulse")).Rom("Pulse.nes").GetProperty("isFavorite").GetInt32());
        Assert.Equal(0, (await owner.Get($"roms/{id}")).GetProperty("isFavorite").GetInt32());
        (await owner.Api("DELETE", $"favorites/{id}")).Is(null);
        Assert.Equal(id, (await reader.Page("/library/favorites")).GetProperty("roms").Single().Text("id"));
        Assert.Empty((await owner.Page("/library/favorites")).GetProperty("roms").EnumerateArray());

        await other.Error("POST", "launch_records", 404, "ROM not found", Form(("rom", id), ("core", "fceumm")));
        await reader.Invalid("POST", "launch_records", Form(("rom", id)), "core");
        await reader.Invalid("GET", "launch_records?page=bad", field: "page");
        foreach (var account in new[] { reader, reader, owner })
            (await account.Api("POST", "launch_records", Form(("rom", id), ("core", "fceumm")))).Is(null);
        var history = await reader.Get("launch_records");
        history.Fields("pagination", "roms");
        history.GetProperty("pagination").Is(new { current = 1, size = 100, total = 1, pages = 1 });
        // launch_records validates page_size but the legacy controller always uses its default size.
        (await reader.Get("launch_records?page_size=1")).GetProperty("pagination").Is(history.GetProperty("pagination"));
        var row = history.GetProperty("roms").Single();
        row.Fields("id", "core", "platform", "count", "isFavorite", "lastLaunched", "fileId", "fileName",
            "gameBoxartFileIds", "gameName", "launchboxGameId", "libretroGameId", "mountedSource", "rawGameMetadata");
        Assert.Equal(id, row.Text("id"));
        Assert.Equal(2, row.GetProperty("count").GetInt32());
        Assert.Equal("fceumm", row.Text("core"));
        Assert.True(row.GetProperty("isFavorite").GetBoolean());
        Assert.Equal(row.Timestamp("lastLaunched"),
            site.Sql("SELECT max(created_at) FROM launch_records WHERE user_id='shared'"));
        (await reader.Page("/library/history")).GetProperty("roms").Single().Is(row);
        Assert.Empty((await reader.Get("launch_records?page=2")).GetProperty("roms").EnumerateArray());
        (await reader.Api("DELETE", launch)).Is(null);
        Assert.Empty((await reader.Get("launch_records")).GetProperty("roms").EnumerateArray());
        var personal = (await owner.Get("launch_records")).GetProperty("roms").Single();
        Assert.Equal(1, personal.GetProperty("count").GetInt32());
        Assert.False(personal.GetProperty("isFavorite").GetBoolean());
        (await reader.Api("DELETE", $"favorites/{id}")).Is(null);
        Assert.Equal(0, (await reader.Get($"roms/{id}")).GetProperty("isFavorite").GetInt32());
        var again = await reader.Api("POST", "favorites", item);
        Assert.Equal(favorite.Text("id"), again.Text("id"));
        Assert.Equal(1, again.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task PrivateCollectionNamesAreNormalizedAndMembershipIsOrderedAndIdempotent()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        var rom = (await owner.UploadRom()).Text("id");
        foreach (var name in new[] { "  ", "two\nlines", new string('x', 61) })
            await reader.Invalid("POST", "collections", new { name }, "name");
        var collection = await reader.Api("POST", "collections", new { name = "  Café games  " }, 201);
        var id = collection.Text("id");
        collection.Is(new { id, name = "Café games" });
        var path = $"collections/{id}";
        var selector = $"collections/for-rom/{rom}";
        var member = $"{path}/roms/{rom}";
        (await reader.Api("POST", "collections", new { name = "CAFE\u0301 GAMES" }, 409)).Is(new { code = "duplicateName" });
        var ownerList = await owner.Api("POST", "collections", new { name = "Café games" }, 201);
        Assert.NotEqual(id, ownerList.Text("id"));
        (await reader.Get(selector)).Single().Is(new { id, name = "Café games", includesGame = false });
        await other.Error("GET", selector, 404, "ROM not found");
        await owner.Error("PATCH", path, 404, "Collection not found", new { name = "Private" });
        await owner.Error("DELETE", path, 404, "Collection not found");
        await owner.Error("PUT", member, 404, "Collection not found");
        await owner.Error("DELETE", member, 404, "Collection not found");
        await reader.Error("PUT", $"{path}/roms/missing", 404, "ROM not found");
        var writes = await Task.WhenAll(reader.Api("PUT", member), reader.Api("PUT", member));
        Assert.All(writes, write => write.Is(null));
        (await reader.Get(selector)).Single().Is(new { id, name = "Café games", includesGame = true });
        (await owner.Get(selector)).Single().Is(new { id = ownerList.Text("id"), name = "Café games", includesGame = false });
        var index = await reader.Page("/library/collections");
        index.GetProperty("collections").Single().Is(new { id, name = "Café games", total = 1 });
        var detail = await reader.Page($"/library/collections/{id}?page=99");
        detail.GetProperty("pagination").Is(new { current = 1, size = 100, pages = 1, total = 1 });
        detail.GetProperty("collection").Is(collection);
        var entry = detail.GetProperty("roms").Single();
        Assert.Equal(rom, entry.Text("id"));
        Assert.False(entry.TryGetProperty("fileId", out _));
        Assert.False(entry.TryGetProperty("userId", out _));
        await owner.Page($"/library/collections/{id}", 404);
        var second = await reader.Api("POST", "collections", new { name = "Weekend" }, 201);
        (await reader.Api("PATCH", path, new { name = "WEEKEND" }, 409)).Is(new { code = "duplicateName" });
        (await reader.Api("PATCH", path, new { name = "  Zulu  " })).Is(new { id, name = "Zulu" });
        (await reader.Get(selector)).Is(new[]
        {
            new { id = second.Text("id"), name = "Weekend", includesGame = false },
            new { id, name = "Zulu", includesGame = true }
        });
        (await owner.Api("DELETE", $"roms/{rom}")).Is(null);
        Assert.Empty((await reader.Page($"/library/collections/{id}")).GetProperty("roms").EnumerateArray());
        (await reader.Api("DELETE", member)).Is(null);
        (await reader.Api("DELETE", member)).Is(null);
        Assert.Equal(0L, site.Sql("SELECT count(*) FROM game_collection_roms WHERE collection_id=$id", ("$id", id)));
        (await reader.Api("DELETE", path)).Is(null);
        await reader.Error("DELETE", path, 404, "Collection not found");
        Assert.NotEqual(id, (await reader.Api("POST", "collections", new { name = "zulu" }, 201)).Text("id"));
        Assert.Equal(0L, site.Sql("SELECT status FROM game_collections WHERE id=$id", ("$id", id)));
    }
}
