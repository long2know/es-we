namespace EsWe.Tests;

public sealed class Roms
{
    private const string ReadOnlyMessage = "You are using a shared library and cannot modify its contents.";

    [Fact]
    public async Task DiscUploadPastKestrelsDefaultLimitRetainsTheLastBytes()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var http = site.Client();
        var disc = new byte[30_000_004];
        "tail"u8.CopyTo(disc.AsSpan(30_000_000));
        var rom = await http.UploadRom("Large.chd", disc, "psx");
        Assert.Equal("psx", rom.Text("platform"));
        using var tail = await http.Request("GET", $"api/v1/roms/{rom.Text("id")}/content", null, 206,
            ("Range", "bytes=30000000-"));
        Assert.Equal("bytes 30000000-30000003/30000004", tail.Content.Headers.ContentRange?.ToString());
        Assert.Equal("tail", await tail.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UploadAndSearchPreserveNamesContentMetadataCasingAndNullableFields()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var http = site.Client();
        var empty = await http.Get("roms");
        empty.Is(new { pagination = new { current = 1, size = 100, total = 0, pages = 0 }, roms = Array.Empty<object>() });
        await http.Invalid("POST", "roms", Upload("Bad.nes", [1], "amiga600"), "platform");
        await http.Invalid("POST", "roms", Form(("platform", "nes")), "file");
        await http.Error("POST", "roms", 400, "File extension .exe is not supported for platform nes",
            Upload("Bad.EXE", [1]));
        var rom = await http.UploadRom("North & South.NES");
        rom.Fields("id", "createdAt", "updatedAt", "status", "fileName", "fileId", "userId", "platform",
            "gameName", "gameBoxartFileIds", "gameDescription", "gameDeveloper", "gameGenres", "gamePlayers",
            "gamePublisher", "gameRating", "gameReleaseDate", "gameReleaseYear", "gameThumbnailFileIds",
            "launchboxGameId", "libretroGameId", "mountedSource", "rawGameMetadata");
        var id = rom.Text("id");
        var file = rom.Text("fileId");
        Assert.NotEmpty(id);
        Assert.Equal("roms/nes/b88e688023540a5f.nes", file);
        Assert.Equal("North & South.NES", rom.Text("fileName"));
        Assert.Equal("owner", rom.Text("userId"));
        Assert.Equal("nes", rom.Text("platform"));
        Assert.Equal(1, rom.GetProperty("status").GetInt32());
        Assert.True(rom.Timestamp("createdAt") <= rom.Timestamp("updatedAt"));
        rom.GetProperty("mountedSource").Is(null);
        rom.GetProperty("rawGameMetadata").Is(null);
        await http.Bytes(FileUrl(file), Cartridge(), "application/octet-stream");
        await http.Bytes($"roms/{id}/content", Cartridge());
        using var head = await http.Request("HEAD", $"api/v1/roms/{id}/content");
        head.Private();
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        var list = await http.Get("roms");
        list.GetProperty("pagination").Is(new { current = 1, size = 100, total = 1, pages = 1 });
        var detail = await http.Get($"roms/{id}");
        detail.Is(list.GetProperty("roms").Single());
        Assert.Equal(0, detail.GetProperty("isFavorite").GetInt32());

        var patched = await http.Api("PATCH", $"roms/{id}", Form(
            ("gameName", "Northern Signal"), ("gameDescription", "Line one\nLine two"), ("gameGenres", "Action,Puzzle"),
            ("gameDeveloper", "Tidal Lab"), ("gamePlayers", "2.9"), ("gamePublisher", "Waves"),
            ("gameReleaseDate", "02/29/2000"), ("fileName", "Must not replace.nes")));
        Assert.Equal("North & South.NES", patched.Text("fileName"));
        Assert.Equal("Northern Signal", patched.Text("gameName"));
        Assert.Equal("Action,Puzzle", patched.Text("gameGenres"));
        Assert.Equal("Line one\nLine two", patched.Text("gameDescription"));
        Assert.Equal(2, patched.GetProperty("gamePlayers").GetInt32());
        Assert.Equal("2000-02-29T00:00:00.000Z", patched.Text("gameReleaseDate"));
        var search = await http.Get("roms/search?query=%20Tidal%20%20Lab%20&page=1&page_size=1&platform=nes");
        search.Fields("platform", "query", "trimmedQuery", "pagination", "roms");
        Assert.Equal(" Tidal  Lab ", search.Text("query"));
        Assert.Equal("Tidal Lab", search.Text("trimmedQuery"));
        Assert.Equal("nes", search.Text("platform"));
        search.GetProperty("pagination").Is(new { current = 1, size = 1, total = 1, pages = 1 });
        search.GetProperty("roms").Single().Is(await http.Get($"roms/{id}"));
        var page2 = await http.Get("roms/search?query=Signal&page=2&page_size=1");
        Assert.False(page2.TryGetProperty("platform", out _));
        Assert.Empty(page2.GetProperty("roms").EnumerateArray());
        await http.Invalid("GET", "roms/search?platform=nes", field: "query");
        await http.Invalid("GET", "roms/search?query=signal&platform=unknown", field: "platform");

        var cleared = await http.Api("PATCH", $"roms/{id}",
            Form(("gameName", ""), ("gamePlayers", "no"), ("gameReleaseDate", "02/29/2001")));
        foreach (var field in new[] { "gameName", "gamePlayers", "gameReleaseDate" })
            cleared.GetProperty(field).Is(null);
        Assert.Equal("Waves", cleared.Text("gamePublisher"));
        var replacement = await http.UploadRom("North & South.NES", [10, 20, 30]);
        Assert.Equal(id, replacement.Text("id"));
        Assert.NotEqual(file, replacement.Text("fileId"));
        await http.Bytes($"roms/{id}/content", [10, 20, 30]);
        await http.Error("GET", FileUrl(file), 404, "File not found");
        Assert.Equal(id, (await http.Get("roms")).GetProperty("roms").Single().Text("id"));
    }

    [Fact]
    public async Task AttachmentListsPreserveOrderAndAccessDependsOnCurrentReferences()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var http = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        var id = (await http.UploadRom()).Text("id");
        var path = $"roms/{id}";
        await reader.Error("POST", path + "/boxart", 403, ReadOnlyMessage, Upload("x.png", Png, null));
        await other.Error("POST", path + "/thumbnail", 404, "ROM not found", Upload("x.png", Png, null));
        await http.Invalid("POST", path + "/thumbnail", Form(("image", "not a file")), "file");
        var cover = (await http.Api("POST", path + "/boxart", Upload("cover.png", Png, null))).GetString()!;
        Assert.StartsWith($"attachments/owner/nes/{id}/", cover);
        Assert.EndsWith(".png", cover);
        await reader.Bytes(FileUrl(cover), Png, "image/png");
        await other.Error("GET", FileUrl(cover), 404, "File not found");
        var first = (await http.Api("POST", path + "/thumbnail", Upload("first.png", Png, null))).GetString()!;
        var list = (await http.Api("POST", path + "/thumbnail", Upload("second.jpg", [1, 2, 3], null))).GetString()!;
        var ids = list.Split(',');
        Assert.Equal(2, ids.Length);
        Assert.Equal(first, ids[0]);
        Assert.NotEqual(cover, first);
        Assert.StartsWith($"attachments/owner/nes/{id}/", ids[1]);
        await reader.Bytes(FileUrl(ids[1]), [1, 2, 3], "image/jpeg");
        var detail = await http.Get(path);
        Assert.Equal(cover, detail.Text("gameBoxartFileIds"));
        Assert.Equal(list, detail.Text("gameThumbnailFileIds"));
        await reader.Error("DELETE", path + "/boxart", 403, ReadOnlyMessage);
        (await http.Api("DELETE", path + "/boxart")).Is(null);
        (await http.Api("DELETE", path + "/thumbnail/" + Uri.EscapeDataString(first))).Is(ids[1]);
        await reader.Error("GET", FileUrl(first), 404, "File not found");
        (await http.Api("DELETE", path + "/thumbnail/" + ids[1])).Is(null);
        await http.Error("GET", FileUrl(cover), 404, "File not found");
        var cleared = await reader.Get(path);
        cleared.GetProperty("gameThumbnailFileIds").Is(null);
        cleared.GetProperty("gameBoxartFileIds").Is(null);
        await http.Error("PATCH", path, 400, "Mounted ES-DE media cannot be attached or edited",
            Form(("gameBoxartFileIds", "mounted/esde/example.png")));
    }

    [Fact]
    public async Task DeletesValidateWholeBatchSoftDeleteHistoryAndRetainReferencedFiles()
    {
        await using var site = new TestSite();
        site.Settings["MAX_ROM_COUNT"] = "2";
        await site.StartAsync();
        using var http = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        var first = await http.UploadRom();
        var id = first.Text("id");
        var second = (await http.UploadRom("Two.nes", [2])).Text("id");
        await http.Error("POST", "roms", 400, "Adding these ROMs would exceed the maximum allowed ROM count of 2.",
            Upload("Three.nes", [3]));
        var file = first.Text("fileId");
        var physical = Path.Combine(site.Storage, file);
        Assert.Equal(Cartridge(), File.ReadAllBytes(physical));
        await reader.Bytes($"roms/{id}/content", Cartridge());
        await reader.Error("POST", "roms", 403, ReadOnlyMessage, Upload("Three.nes", [3]));
        await reader.Error("PATCH", $"roms/{id}", 403, ReadOnlyMessage, Form(("gameName", "blocked")));
        await reader.Error("DELETE", $"roms/{id}", 403, ReadOnlyMessage);
        await other.Error("GET", $"roms/{id}", 404, "ROM not found");
        await other.Error("GET", $"roms/{id}/content", 404, "ROM not found");
        await other.Error("GET", FileUrl(file), 404, "File not found");
        var reference = await other.UploadRom("Different owner.nes");
        Assert.Equal(file, reference.Text("fileId"));
        (await http.Api("POST", "launch_records", Form(("rom", id), ("core", "fceumm")))).Is(null);
        await http.Invalid("DELETE", "roms?ids=", field: "ids");
        await http.Error("DELETE", $"roms?ids={id},{reference.Text("id")}", 404, "ROM not found");
        Assert.Equal(id, (await http.Get("launch_records")).GetProperty("roms").Single().Text("id"));
        (await http.Api("DELETE", $"roms?ids=%20{id},,{second}")).Is(null);
        Assert.Empty((await http.Get("roms")).GetProperty("roms").EnumerateArray());
        Assert.Empty((await http.Get("launch_records")).GetProperty("roms").EnumerateArray());
        Assert.Equal(2L, site.Sql("SELECT count(*) FROM roms WHERE status=0 AND user_id='owner'"));
        Assert.Equal(0L, site.Sql("SELECT status FROM launch_records WHERE user_id='owner'"));
        await http.Error("GET", FileUrl(file), 404, "File not found");
        await other.Bytes(FileUrl(file), Cartridge());
        (await other.Api("DELETE", $"roms/{reference.Text("id")}")).Is(null);
        Assert.False(File.Exists(physical));
    }
}
