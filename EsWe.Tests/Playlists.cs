namespace EsWe.Tests;

public sealed class Playlists
{
    [Fact]
    public async Task ExplicitPlayStationPlaylistServesIndexedDiscsInOrderAndBindsStateToRevision()
    {
        await using var site = new TestSite(mounted: true);
        var descriptor = "\uFEFF#EXTM3U\r\nParts/Blue.CHD\r\n# second\r\nRed.chd\n"u8.ToArray();
        site.Source("roms/ps1/Set/Show.m3u", descriptor);
        site.Source("roms/ps1/Set/Red.chd", "red"u8.ToArray());
        var blue = site.Source("roms/ps1/Set/Parts/Blue.CHD", "blue data"u8.ToArray());
        site.Source("roms/ps1/Set/Broken.m3u", "Red.chd\nAbsent.chd\n"u8.ToArray());
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var http = site.Client();
        using var other = site.Client("other");
        var list = await http.Get("roms");
        Assert.Equal(4, list.GetProperty("pagination").GetProperty("total").GetInt32());
        var game = list.Rom("Set/Show.m3u");
        var id = game.Text("id");
        var page = $"/library/platform/psx/rom/Set%2FShow.m3u?rom_id={id}";
        var source = game.GetProperty("mountedSource");
        var playlist = source.GetProperty("playlist");
        var revision = playlist.Text("revision");
        var discs = playlist.GetProperty("discs");
        Assert.Equal(["ps1/Set/Parts/Blue.CHD", "ps1/Set/Red.chd"], discs.EnumerateArray().Select(d => d.Text("path")));
        Assert.Equal(Digest(JsonSerializer.SerializeToUtf8Bytes(new object[] { "mounted-psx-m3u-v1", source.Text("revision"), discs })), revision);
        var first = $"roms/{id}/discs/1?revision={revision}";
        var second = $"roms/{id}/discs/2?revision={revision}";
        await http.Bytes($"roms/{id}/content", descriptor);
        await other.Bytes(first, "blue data"u8.ToArray(), "application/octet-stream");
        await http.Bytes(second, "red"u8.ToArray(), "application/octet-stream");
        using var head = await http.Request("HEAD", "api/v1/" + first);
        Assert.Equal(9, head.Content.Headers.ContentLength);
        Assert.Equal($"\"{discs[0].Text("revision")}\"", head.Headers.ETag?.Tag);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        await http.Invalid("GET", $"roms/{id}/discs/0?revision={revision}", field: "disc");
        await http.Invalid("GET", $"roms/{id}/discs/1?revision=invalid", field: "revision");
        await http.Error("GET", $"roms/{id}/discs/3?revision={revision}", 404, "Mounted playlist disc not found");
        await http.Error("GET", $"roms/{id}/discs/9?revision={revision}", 400, "Disc number exceeds the platform limit");
        var broken = list.Rom("Set/Broken.m3u");
        broken.GetProperty("mountedSource").GetProperty("playlistIssue").Is(new { code = "Missing", line = 2 });
        await http.Error("GET", $"roms/{broken.Text("id")}/discs/1?revision={revision}", 404, "Mounted playlist not found");
        const string mismatch = "This save does not match the mounted playlist; reload the game";
        const string core = "pcsx_rearmed";
        await http.Error("POST", "states", 409, mismatch, State(id, core: core));
        await http.Error("POST", "states", 409, mismatch, State(id, "manual", core, 3, revision));
        await http.Error("POST", "states", 409, mismatch, State(broken.Text("id"), "manual", core, 1, revision));
        await http.Error("POST", "states", 409, "This save requires the correct emulator for the mounted playlist",
            State(id, "manual", "puae", 1, revision));
        var saved = await http.Api("POST", "states", State(id, "auto", core, 2, revision));
        saved.GetProperty("playlist").Is(new { disc = 2, revision });
        (await http.Page(page)).GetProperty("state").Is(saved);
        Assert.True((await http.Page("/library/platform/psx")).Rom("Set/Show.m3u").GetProperty("canResume").GetBoolean());
        Assert.False((await other.Get("roms")).Rom("Set/Show.m3u").TryGetProperty("canResume", out _));
        await other.Error("GET", FileUrl(saved.Text("fileId")), 404, "File not found");
        Assert.Equal(before, site.SourceSnapshot());
        File.WriteAllText(blue, "blue replacement");
        using var changed = await http.Request("HEAD", "api/v1/" + first, status: 409);
        Assert.Empty(await changed.Content.ReadAsByteArrayAsync());
        await http.Api("POST", "mounted-library");
        var refreshed = (await http.Get($"roms/{id}")).GetProperty("mountedSource");
        var next = refreshed.GetProperty("playlist").Text("revision");
        Assert.NotEqual(revision, next);
        Assert.Equal(source.Text("revision"), refreshed.Text("revision"));
        await http.Error("GET", second, 409, "Mounted playlist changed; reload the game before loading a disc");
        await http.Bytes(first.Replace(revision, next), "blue replacement"u8.ToArray());
        await http.Error("POST", "states", 409, mismatch, State(id, "auto", core, 2, revision));
        (await http.Page(page)).GetProperty("state").Is(null);
        Assert.False((await http.Page("/library/platform/psx")).Rom("Set/Show.m3u").TryGetProperty("canResume", out _));
        (await http.Get($"states?rom={id}&type=auto")).Single().Is(saved);
    }

    [Fact]
    public async Task NumberedAmigaFolderCreatesOnlyAVirtualPlaylistAndKeepsAllMembersRevisionBound()
    {
        await using var site = new TestSite(mounted: true);
        var names = Enumerable.Range(1, 10).Select(i => $"Relay (Disk {i} of 10).adf").ToArray();
        const string folder = "amiga1200/Nested/Relay.m3u";
        foreach (var name in names.Reverse()) site.Source($"roms/{folder}/{name}", Encoding.UTF8.GetBytes(name));
        var before = site.SourceSnapshot();
        var scan = await site.StartIndexedAsync();
        using var http = site.Client();
        scan.GetProperty("platforms").Single().Is(new { indexed = 1, platform = "amiga1200", unsupported = 0 });
        var rom = (await http.Get("roms")).GetProperty("roms").Single();
        var id = rom.Text("id");
        Assert.Equal("Nested/Relay.m3u/Relay.m3u", rom.Text("fileName"));
        var source = rom.GetProperty("mountedSource");
        var playlist = source.GetProperty("playlist");
        Assert.True(playlist.GetProperty("inferred").GetBoolean());
        var revision = playlist.Text("revision");
        Assert.Equal(names.Select(name => $"{folder}/{name}"),
            playlist.GetProperty("discs").EnumerateArray().Select(d => d.Text("path")));
        var descriptor = Encoding.UTF8.GetBytes(string.Join('\n', names) + "\n");
        await http.Bytes($"roms/{id}/content", descriptor);
        await http.Bytes(FileUrl(rom.Text("fileId")), descriptor);
        var tenth = $"roms/{id}/discs/10?revision={revision}";
        using var disk = await http.Request("GET", "api/v1/" + tenth);
        Assert.Equal("inline; filename=\"disc-10.adf\"", disk.Content.Headers.ContentDisposition?.ToString());
        Assert.Equal(names[9], await disk.Content.ReadAsStringAsync());
        var state = await http.Api("POST", "states", State(id, "manual", "puae", 10, revision));
        state.GetProperty("playlist").Is(new { disc = 10, revision });
        var oldPage = $"/library/platform/amiga/rom/Nested%2FRelay.m3u%2FRelay.m3u?rom_id={id}";
        (await http.Page(oldPage)).Is(new { redirect = oldPage.Replace("/amiga/", "/amiga1200/") });
        Assert.Equal(before, site.SourceSnapshot());
        Assert.False(File.Exists(Path.Combine(site.Sources, $"roms/{folder}/Relay.m3u")));
        site.Source($"roms/{folder}/{names[0]}", [1, 2]);
        await http.Error("GET", tenth, 409, "Mounted file changed; rescan the mounted library before loading");
        await http.Api("POST", "mounted-library");
        var updated = (await http.Get("roms")).GetProperty("roms").Single();
        Assert.Equal(id, updated.Text("id"));
        Assert.NotEqual(revision, updated.GetProperty("mountedSource").GetProperty("playlist").Text("revision"));
    }
}
