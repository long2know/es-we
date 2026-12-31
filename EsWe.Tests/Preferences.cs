namespace EsWe.Tests;

public sealed class Preferences
{
    [Fact]
    public async Task PersonalSettingsMergeDeeplyReplaceListsAndApplyUserDateFormat()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        var defaults = await owner.Get("preference");
        defaults.Fields("ui", "input", "emulator");
        defaults.GetProperty("ui").GetProperty("platforms")
            .Is(new[] { "arcade", "atari2600", "gb", "gba", "gbc", "genesis", "nes", "snes" });
        Assert.Equal("escape", defaults.GetProperty("input").GetProperty("keyboardMapping").Text("$pause"));
        Assert.Equal("fceumm", defaults.GetProperty("emulator").GetProperty("platform").GetProperty("nes").Text("core"));
        var id = (await owner.UploadRom()).Text("id");
        var settings = await owner.Api("POST", "preference", new
        {
            emulator = new { platform = new { nes = new { rewindEnabled = false } }, autoSaveInterval = 30 },
            input = new { keyboardMapping = new Dictionary<string, string> { ["$pause"] = "p", ["input_player1_a"] = "a" } },
            ui = new { language = "fr", dateFormat = "dd/MM/yyyy", platforms = new[] { "unknown", "gb", "gb", "cdtv" } }
        });
        settings.GetProperty("ui").GetProperty("platforms").Is(new[] { "gb" });
        Assert.Empty((await owner.Get("roms")).GetProperty("roms").EnumerateArray());
        Assert.Equal(id, (await reader.Get("roms")).GetProperty("roms").Single().Text("id"));
        var rom = await owner.Api("PATCH", $"roms/{id}", Form(("gameReleaseDate", "21/02/1991")));
        Assert.Equal("1991-02-21T00:00:00.000Z", rom.Text("gameReleaseDate"));
        var merged = await owner.Api("POST", "preference", new
        {
            emulator = new { platform = new { nes = new { core = "nestopia" } } },
            ui = new { platforms = new[] { "nes" }, language = (string?)null }
        });
        merged.GetProperty("ui").GetProperty("platforms").Is(new[] { "nes" });
        Assert.Equal("auto", merged.GetProperty("ui").Text("language"));
        Assert.Equal("dd/MM/yyyy", merged.GetProperty("ui").Text("dateFormat"));
        merged.GetProperty("input").GetProperty("keyboardMapping").Is(new Dictionary<string, string>
        { ["$pause"] = "p", ["input_player1_a"] = "a" });
        var emulator = merged.GetProperty("emulator");
        Assert.Equal(30, emulator.GetProperty("autoSaveInterval").GetInt32());
        var nes = emulator.GetProperty("platform").GetProperty("nes");
        Assert.Equal("nestopia", nes.Text("core"));
        Assert.False(nes.GetProperty("rewindEnabled").GetBoolean());
        (await owner.Get("preference")).Is(merged);
        (await reader.Get("preference")).Is(defaults);
        Assert.Equal(1L, site.Sql("SELECT count(*) FROM user_preferences WHERE user_id='owner'"));
    }

    [Fact]
    public async Task UploadedBiosUsesVirtualNameAndFileVisibilityFollowsPersonalPreference()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        const string bios = "preference/bioses";
        await owner.Invalid("POST", bios, Upload("palette.bin", [0], "amiga1200"), "platform");
        await owner.Invalid("DELETE", bios + "?platform=nes&fileName=palette.bin", field: "file_name");
        var bytes = "testing bios"u8.ToArray();
        var added = await owner.Api("POST", bios, Upload("palette.bin", bytes));
        var fileId = Bioses(added).Single().Text("fileId");
        Assert.Equal("bioses/nes/651cddf5ea45e4c6.bin", fileId);
        Bioses(added).Single().Is(new { fileId, fileName = "palette.bin" });
        await owner.Bytes(FileUrl(fileId), bytes, "application/octet-stream");
        await reader.Error("GET", FileUrl(fileId), 404, "File not found");
        var replaced = Bioses(await owner.Api("POST", bios, Upload("palette.bin", [6, 3]))).Single();
        Assert.NotEqual(fileId, replaced.Text("fileId"));
        await owner.Error("GET", FileUrl(fileId), 404, "File not found");
        var removed = await owner.Api("DELETE", bios + "?platform=nes&file_name=palette.bin");
        Assert.Empty(Bioses(removed).EnumerateArray());
        await owner.Error("GET", FileUrl(replaced.Text("fileId")), 404, "File not found");
        var filtered = await owner.Api("POST", "preference", new
        {
            emulator = new { platform = new { nes = new { bioses = new[] { new { fileName = "invalid", fileId = "mounted/bios/invalid" } } } } }
        });
        Assert.Empty(Bioses(filtered).EnumerateArray());

        static JsonElement Bioses(JsonElement result) =>
            result.GetProperty("emulator").GetProperty("platform").GetProperty("nes").GetProperty("bioses");
    }

    [Fact]
    public async Task GameCoreOverrideIsPrivateAndResumesOnlyTheSelectedCore()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        var id = (await owner.UploadRom()).Text("id");
        var path = $"preference/roms/{id}/core";
        var page = $"/library/platform/nes/rom/Pulse.nes?rom_id={id}";
        var state = await reader.Api("POST", "states", State(id));
        await reader.Invalid("PUT", path, new { core = "invalid-core" }, "core");
        await reader.Error("PUT", path, 422, "Emulator choice is not available for this game", new { core = "mgba" });
        await other.Error("PUT", path, 404, "ROM not found", new { core = "nestopia" });
        (await reader.Api("PUT", path, new { core = "nestopia" })).Is(new { core = "nestopia" });
        var chosen = await reader.Page(page);
        Assert.Equal("nestopia", chosen.Text("core"));
        chosen.GetProperty("gameCorePreference").Is(new { @override = "nestopia", platformCore = "fceumm" });
        Assert.False(chosen.TryGetProperty("state", out var previous) && previous.ValueKind == JsonValueKind.Object);
        var original = await owner.Page(page);
        Assert.Equal("fceumm", original.Text("core"));
        original.GetProperty("gameCorePreference").Is(new { @override = (string?)null, platformCore = "fceumm" });
        (await reader.Api("PUT", path, new { core = (string?)null })).Is(new { core = (string?)null });
        var restored = await reader.Page(page);
        Assert.Equal("fceumm", restored.Text("core"));
        restored.GetProperty("state").Is(state);
        Assert.Equal(0L, site.Sql("SELECT status FROM rom_core_preferences WHERE user_id='shared'"));
    }
}
