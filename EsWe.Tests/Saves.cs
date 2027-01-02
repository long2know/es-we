using System.Net.Http.Json;

namespace EsWe.Tests;

public sealed class Saves
{
    private const string AccountHeader = "x-retroassembly-account";
    private const string SaveConflict = "In-game save changed; exit and start again before syncing";
    private const string Changed = "The game changed; exit and start again";
    private static readonly object Empty = new { data = (string?)null, version = (string?)null };

    [Fact]
    public async Task ResumeHintsUseTheViewerAndCurrentCoreNotTheOwnerOrLastLaunch()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        var id = (await owner.UploadRom()).Text("id");
        var personal = await owner.Api("POST", "states", State(id));
        var alternate = await reader.Api("POST", "states", State(id, core: "nestopia"));
        await reader.Api("POST", "states", State(id, "auto"));
        foreach (var account in new[] { owner, reader })
            await account.Api("POST", "launch_records", Form(("rom", id), ("core", "fceumm")));

        await Check(owner, true);
        await Check(reader, false);
        var preference = $"preference/roms/{id}/core";
        await reader.Api("PUT", preference, new { core = "nestopia" });
        await Check(reader, true);
        await Check(owner, true);
        await reader.Api("POST", "preference", new { emulator = new { platform = new { nes = new { core = "nestopia" } } } });
        await reader.Api("PUT", preference, new { core = "fceumm" });
        await Check(reader, false);
        await reader.Api("PUT", preference, new { core = (string?)null });
        await Check(reader, true);
        await reader.Api("DELETE", $"states/{alternate.Text("id")}");
        await Check(reader, false);
        Assert.Equal(3L, site.Sql("SELECT count(*) FROM states"));
        Assert.Equal(2L, site.Sql("SELECT count(*) FROM launch_records"));

        async Task Check(HttpClient http, bool expected)
        {
            var home = await http.Page("/library");
            Assert.Equal(expected, home.GetProperty("state").ValueKind == JsonValueKind.Object);
            var recent = home.GetProperty("recentlyLaunchedRoms").Single();
            Assert.Equal("fceumm", recent.Text("core"));
            foreach (var row in new[]
            {
                (await http.Page("/library/platform/nes")).Rom("Pulse.nes"),
                (await http.Get("roms/search?query=Pulse")).Rom("Pulse.nes"),
                (await http.Get("launch_records")).Rom("Pulse.nes"),
                home.GetProperty("newAddedRoms").Single(), recent
            })
            {
                Assert.Equal(id, row.Text("id"));
                Assert.Equal(expected, row.TryGetProperty("canResume", out var hint));
                if (expected) Assert.True(hint.GetBoolean());
                Assert.False(row.TryGetProperty("state", out _));
                Assert.DoesNotContain("states/", row.GetRawText());
                Assert.DoesNotContain(personal.Text("id"), row.GetRawText());
                Assert.DoesNotContain(alternate.Text("id"), row.GetRawText());
            }
        }
    }

    [Fact]
    public async Task ResumeHintsExcludeDisabledCoresAndIncompatibleSnapshotMetadata()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/atarijaguar/Pulse.j64", [1]);
        site.Source("roms/vic20/Pulse.a0", [2]);
        site.Source("roms/nes/Pulse.nes", Cartridge());
        await site.StartIndexedAsync();
        using var http = site.Client();
        await http.Api("POST", "preference", new { ui = new { platforms = new[] { "nes", "atarijaguar", "vic20" } } });
        var games = await http.Get("roms");
        foreach (var (file, core) in new[]
                 { ("Pulse.j64", "virtualjaguar"), ("Pulse.a0", "vice_xvic"), ("Pulse.nes", "fceumm") })
            await http.Api("POST", "states", State(games.Rom(file).Text("id"), core: core));

        var results = await http.Get("roms/search?query=Pulse");
        Assert.False(results.Rom("Pulse.j64").TryGetProperty("canResume", out _));
        Assert.False(results.Rom("Pulse.a0").TryGetProperty("canResume", out _));
        Assert.True(results.Rom("Pulse.nes").GetProperty("canResume").GetBoolean());

        // A rejected newest manual snapshot must not make the UI promise an older one.
        var latest = await http.Api("POST", "states", State(games.Rom("Pulse.nes").Text("id")));
        foreach (var (platform, file, playlist) in new[]
                 { ("gb", "unused", ""), ("nes", " \t\u2000\ufeff", ""), ("nes", "unused", "{}") })
        {
            site.Sql("UPDATE states SET platform = $platform, file_id = $file, playlist = nullif($playlist, '') WHERE id = $id",
                ("$id", latest.Text("id")), ("$platform", platform), ("$file", file), ("$playlist", playlist));
            Assert.False((await http.Get("roms")).Rom("Pulse.nes").TryGetProperty("canResume", out _));
        }
    }

    [Fact]
    public async Task StateFilesArePrivateAndAutoRetentionNeverDeletesManualSlots()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        var id = (await owner.UploadRom()).Text("id");
        var manual = await reader.Api("POST", "states", State(id));
        var stateId = manual.Text("id");
        manual.Fields("id", "romId", "userId", "core", "type", "platform", "fileId", "thumbnailFileId", "status",
            "createdAt", "updatedAt", "playlist");
        Assert.Equal(id, manual.Text("romId"));
        Assert.Equal("shared", manual.Text("userId"));
        Assert.Equal("fceumm", manual.Text("core"));
        Assert.Equal("manual", manual.Text("type"));
        Assert.Equal("nes", manual.Text("platform"));
        Assert.Equal(1, manual.GetProperty("status").GetInt32());
        Assert.True(manual.Timestamp("createdAt") <= manual.Timestamp("updatedAt"));
        manual.GetProperty("playlist").Is(null);
        Assert.StartsWith($"states/shared/nes/{id}/", manual.Text("fileId"));
        Assert.EndsWith(".state", manual.Text("fileId"));
        Assert.Equal(Path.ChangeExtension(manual.Text("fileId"), ".png"), manual.Text("thumbnailFileId"));
        var state = FileUrl(manual.Text("fileId"));
        var image = FileUrl(manual.Text("thumbnailFileId"));
        await reader.Bytes(state, [0, 7, 255, 2], "application/octet-stream");
        await reader.Bytes(image, Png, "image/png");
        await owner.Error("GET", state, 404, "File not found");
        await owner.Error("GET", image, 404, "File not found");
        Assert.Empty((await owner.Get($"roms/{id}/states")).EnumerateArray());
        (await owner.Api("DELETE", $"states/{stateId}")).Is(null);
        (await reader.Get($"states?rom={id}&type=manual")).Single().Is(manual);
        await other.Error("POST", "states", 404, "ROM not found", State(id));
        await reader.Invalid("GET", $"states?rom={id}", field: "type");
        await reader.Invalid("GET", $"roms/{id}/states?type=all", field: "type");
        await reader.Invalid("POST", "states", State(id, "invalid"), "type");
        await reader.Error("POST", "states", 400, "Disc metadata is only accepted for mounted playlists",
            State(id, disc: 1));

        var first = await reader.Api("POST", "states", State(id, "auto"));
        await reader.Bytes(FileUrl(first.Text("fileId")), [0, 7, 255, 2]);
        var newest = await reader.Api("POST", "states", State(id, "auto"));
        (await reader.Get($"roms/{id}/states?type=auto")).Single().Is(newest);
        (await reader.Get($"roms/{id}/states")).Single().Is(manual);
        await reader.Error("GET", FileUrl(first.Text("fileId")), 404, "File not found");
        Assert.False(File.Exists(Path.Combine(site.Storage, first.Text("thumbnailFileId"))));
        var page = await reader.Page("/library");
        page.GetProperty("state").Is(manual);
        Assert.Equal(id, page.GetProperty("recentlySavedRoms").Single().Text("id"));
        (await reader.Api("DELETE", $"states/{stateId}")).Is(null);
        Assert.Empty((await reader.Get($"states?rom={id}&type=manual")).EnumerateArray());
        await reader.Error("GET", state, 404, "File not found");
        Assert.False(File.Exists(Path.Combine(site.Storage, manual.Text("fileId"))));
        Assert.False(File.Exists(Path.Combine(site.Storage, manual.Text("thumbnailFileId"))));
        Assert.Equal(0L, site.Sql("SELECT status FROM states WHERE id=$id", ("$id", stateId)));
    }

    [Fact]
    public async Task InGameRamUsesAtomicCreateAndVersionedUpdatesScopedToAccountAndBytes()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var http = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        var bytes = Cartridge();
        var rom = await http.UploadRom(bytes: bytes);
        var id = rom.Text("id");
        var path = $"roms/{id}/in-game-save?core=fceumm&romDigest={Digest(bytes)}";
        await http.Invalid("GET", path, field: AccountHeader);
        http.DefaultRequestHeaders.Add(AccountHeader, "owner");
        other.DefaultRequestHeaders.Add(AccountHeader, "other");
        await other.Error("GET", path, 404, "ROM not found");
        await reader.Error("GET", path, 409, "Signed-in account changed; exit and start again", null, (AccountHeader, "owner"));
        reader.DefaultRequestHeaders.Add(AccountHeader, "shared");
        (await http.Get(path)).Is(Empty);
        var first = await Race(http, path, null, 1);
        var next = await Race(http, path, first, 3);
        Assert.NotEqual(first, next);
        (await reader.Get(path)).Is(Empty);
        var data = Ram(5);
        await reader.Error("PUT", path, 409, SaveConflict, new { data, version = next });
        var separate = await reader.Api("PUT", path, new { data, version = (string?)null });
        (await reader.Get(path)).Is(new { data, version = separate.Text("version") });
        await http.Error("PUT", path, 409, SaveConflict, new { data, version = first });
        Assert.Equal(next, (await http.Get(path)).Text("version"));
        Assert.Empty((await http.Get($"roms/{id}/states")).EnumerateArray());

        var core = $"preference/roms/{id}/core";
        await http.Api("PUT", core, new { core = "nestopia" });
        await http.Error("GET", path, 409, Changed);
        await http.Error("PUT", path, 409, Changed, new { data, version = next });
        await http.Api("PUT", core, new { core = (string?)null });
        Assert.Equal(next, (await http.Get(path)).Text("version"));

        // Change an interior byte without changing the partial-digest storage ID.
        var edited = Cartridge();
        edited[8000] = 0x81;
        File.WriteAllBytes(Path.Combine(site.Storage, rom.Text("fileId")), edited);
        await http.Error("GET", path, 409, Changed);
        await http.Error("PUT", path, 409, Changed, new { data, version = next });
        var fresh = path.Replace(Digest(bytes), Digest(edited));
        (await http.Get(fresh)).Is(Empty);
        await http.Error("PUT", fresh, 409, SaveConflict, new { data, version = next });
        Assert.Equal(2L, site.Sql("SELECT count(*) FROM in_game_saves WHERE source=$source", ("$source", Digest(bytes))));
    }

    private static string Ram(byte value) => Convert.ToBase64String(Enumerable.Repeat(value, 8192).ToArray());

    private static async Task<string> Race(HttpClient http, string path, string? version, byte seed)
    {
        var contenders = new[] { Ram(seed), Ram((byte)(seed + 1)) };
        var replies = await Task.WhenAll(contenders.Select(data => http.PutAsJsonAsync("api/v1/" + path, new { data, version })));
        using var first = replies[0];
        using var second = replies[1];
        Assert.Equal([200, 409], replies.Select(r => (int)r.StatusCode).Order());
        Assert.All(replies, r => r.Private());
        var winner = first.IsSuccessStatusCode ? 0 : 1;
        (await replies[1 - winner].Content.ReadFromJsonAsync<JsonElement>()).Is(new { message = SaveConflict });
        var result = await replies[winner].Content.ReadFromJsonAsync<JsonElement>();
        result.Fields("version");
        var next = result.Text("version");
        Assert.Equal(4, Guid.ParseExact(next, "D").Version);
        (await http.Get(path)).Is(new { data = contenders[winner], version = next });
        return next;
    }

    [Fact]
    public async Task StrictRamBindingsAndBoundedPayloadCannotCreatePartialOrForeignSaves()
    {
        await using var site = new TestSite(mounted: true);
        var source = site.Source("roms/nes/Battery.nes", Cartridge());
        site.Source("roms/nes/Plain.nes", [1, 2, 3]);
        await site.StartIndexedAsync();
        using var http = site.Client();
        http.DefaultRequestHeaders.Add(AccountHeader, "owner");
        var list = await http.Get("roms");
        var game = list.Rom("Battery.nes");
        var id = game.Text("id");
        var revision = game.GetProperty("mountedSource").Text("revision");
        var digest = Digest(Cartridge());
        var unbound = $"roms/{id}/in-game-save?core=fceumm&romDigest={digest}";
        var path = $"{unbound}&revision={revision}";
        await http.Error("GET", unbound, 409, Changed);
        await http.Invalid("GET", path + "&userId=other");
        await http.Invalid("GET", path.Replace("fceumm", "nestopia"), field: "core");
        await http.Invalid("GET", path.Replace(digest, "invalid"), field: "romDigest");
        var plain = list.Rom("Plain.nes");
        var unsupported = $"roms/{plain.Text("id")}/in-game-save?core=fceumm&romDigest={Digest([1, 2, 3])}" +
            $"&revision={plain.GetProperty("mountedSource").Text("revision")}";
        await http.Error("GET", unsupported, 422, "In-game save sync is not supported for this cartridge");
        var data = Ram(75);
        var valid = new { data, version = (string?)null };
        await http.Invalid("PUT", path, new { data = "AQ==", version = (string?)null }, "data");
        await http.Invalid("PUT", path, new { data, version = "not-a-uuid" }, "version");
        await http.Invalid("PUT", path, new { data, version = (string?)null, userId = "other" });
        await http.Error("PUT", path, 413, "In-game save payload too large",
            new { data = new string('A', 12000), version = (string?)null });
        Assert.Equal(0L, site.Sql("SELECT count(*) FROM in_game_saves"));
        var save = await http.Api("PUT", path, valid);
        (await http.Get(path)).Is(new { data, version = save.Text("version") });
        Assert.Equal($"{revision}:{digest}", site.Sql("SELECT source FROM in_game_saves"));
        var replacement = Cartridge();
        replacement[1000] = 0x10;
        File.WriteAllBytes(source, replacement);
        using var changed = await http.Request("GET", $"api/v1/{path}", status: 409);
        changed.Private();
        await http.Api("POST", "mounted-library");
        await http.Error("GET", path, 409, Changed);
        var newRevision = (await http.Get($"roms/{id}")).GetProperty("mountedSource").Text("revision");
        Assert.NotEqual(revision, newRevision);
        (await http.Get(path.Replace(revision, newRevision).Replace(digest, Digest(replacement)))).Is(Empty);
    }
}
