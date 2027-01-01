using System.IO.Compression;

namespace EsWe.Tests;

public sealed class MountedSystems
{
    private static readonly (string System, string Platform, string Extension, string Core, string Title)[] Games =
    [
        ("3do", "3do", "iso", "opera", "3DO"),
        ("arduboy", "arduboy", "hex", "ardens", "Arduboy"),
        ("atarijaguar", "atarijaguar", "j64", "virtualjaguar", "Atari Jaguar"),
        ("c64", "c64", "prg", "vice_x64sc", "Commodore 64"),
        ("nds", "nds", "nds", "desmume2015", "Nintendo DS"),
        ("NeoGeoCDJP", "neogeocd", "CHD", "neocd", "Neo Geo CD"),
        ("tg-cd", "pcenginecd", "chd", "mednafen_pce_fast", "PC Engine CD"),
        ("saturn", "saturn", "iso", "yabause", "Sega Saturn"),
        ("MegaCDJP", "segacd", "chd", "genesis_plus_gx", "Sega CD"),
        ("SuperGrafx", "supergrafx", "SGX", "geargrafx", "SuperGrafx"),
        ("uzebox", "uzebox", "uze", "uzem", "Uzebox"),
        ("Vectrex", "vectrex", "vec", "vecx", "Vectrex"),
        ("vic20", "vic20", "a0", "vice_xvic", "Commodore VIC-20")
    ];

    [Fact]
    public async Task MountedSystemsRequireOptInAndReadXmlAndCoversFromTheirExactDesktopFolders()
    {
        await using var site = new TestSite(mounted: true);
        foreach (var game in Games)
        {
            var stem = "Shelf/" + game.Platform;
            site.Source($"roms/{game.System}/{stem}.{game.Extension}", [1, 2, 3]);
            site.Source($"gamelists/{game.System}/gamelist.xml", Encoding.UTF8.GetBytes($"""
                <gameList><game><path>./{stem}.{game.Extension}</path><name>From {game.System}</name>
                <playcount>99</playcount><favorite>true</favorite></game></gameList>
                """));
            site.Source($"media/{game.System}/covers/{stem}.png", Png);
        }
        var before = site.SourceSnapshot();
        var scan = await site.StartIndexedAsync();
        Assert.Equal(Games.Length, scan.GetProperty("indexed").GetInt32());
        Assert.Equal(0, scan.GetProperty("unsupported").GetInt32());
        Assert.False(scan.GetProperty("automaticMetadataEnabled").GetBoolean());
        using var http = site.Client();
        using var other = site.Client("other");
        Assert.Empty((await http.Get("roms")).GetProperty("roms").EnumerateArray());
        var platforms = Games.Select(game => game.Platform).ToArray();
        var enabled = await http.Api("POST", "preference", new { ui = new { platforms = platforms.Reverse() } });
        enabled.GetProperty("ui").GetProperty("platforms").Is(platforms);
        var list = await http.Get("roms");
        foreach (var (system, platform, extension, core, title) in Games)
        {
            var name = $"Shelf/{platform}.{extension}";
            var rom = list.Rom(name);
            var id = rom.Text("id");
            Assert.Equal(platform, rom.Text("platform"));
            Assert.Equal($"From {system}", rom.Text("gameName"));
            var source = rom.GetProperty("mountedSource");
            Assert.Equal($"{system}/{name}", source.Text("path"));
            Assert.Equal("disabled", source.Text("metadata"));
            var cover = source.GetProperty("esde").GetProperty("media").Single();
            await http.Bytes(FileUrl(cover.Text("fileId")), Png, "image/png");
            await http.Bytes($"roms/{id}/content", [1, 2, 3]);
            var grid = $"/library/platform/{platform}";
            Assert.Equal(title, (await http.Page(grid)).Text("title"));
            var game = await http.Page($"{grid}/rom/{Uri.EscapeDataString(name)}?rom_id={id}");
            Assert.Equal(core, game.Text("core"));
            var settings = enabled.GetProperty("emulator").GetProperty("platform").GetProperty(platform);
            Assert.False(settings.GetProperty("rewindEnabled").GetBoolean());
            await http.Page($"/demo/platform/{platform}", 404);
            await http.Invalid("POST", "roms", Upload("user." + extension, [8], platform), "platform");
            await http.Invalid("POST", "preference/bioses", Upload("user.bin", [8], platform), "platform");
        }
        Assert.Empty((await other.Get("roms")).GetProperty("roms").EnumerateArray());
        Assert.Empty((await http.Get("launch_records")).GetProperty("roms").EnumerateArray());
        Assert.Equal(before, site.SourceSnapshot());

        await site.StopAsync();
        site.Settings["ENABLE_SHARED_ROM_LIBRARY"] = "false";
        await site.StartAsync();
        using var unmounted = site.Client();
        Assert.Empty((await unmounted.Get("preference")).GetProperty("ui").GetProperty("platforms").EnumerateArray());
        await unmounted.Page("/library/platform/nds", 404);
        var saved = await unmounted.Api("POST", "preference", new { ui = new { platforms = platforms.Append("nes") } });
        saved.GetProperty("ui").GetProperty("platforms").Is(new[] { "nes" });
    }

    [Fact]
    public async Task CoreOverridesRemainPrivateAndPersonalBiosCannotSatisfyMountedDiscRequirements()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/megacd/Region.chd", [1]);
        site.Source("roms/megacdjp/Regional.chd", [1]);
        site.Source("roms/megacdjp/Tagged (USA).chd", [1]);
        site.Source("roms/c64/Pulse.crt", [2]);
        site.Source("roms/pcenginecd/Disc.chd", [3]);
        site.Source("roms/3do/Opera.chd", [4]);
        site.Source("roms/neogeocd/Front.chd", [5]);
        site.Source("roms/saturn/Orbit.chd", [6]);
        foreach (var file in new[] { "bios_CD_U.bin", "syscard3.pce", "panafz1.bin", "neocd/neocd_f.rom", "saturn_bios.bin" })
            site.Source($"bios/{file}", "invalid firmware"u8.ToArray());
        var before = site.SourceSnapshot();
        var scan = await site.StartIndexedAsync();
        Assert.Equal(0, scan.GetProperty("biosCount").GetInt32());
        Assert.Equal(5, scan.GetProperty("warnings").GetArrayLength());
        using var http = site.Client();
        using var other = site.Client("other");
        await http.Api("POST", "preference/bioses", Upload("bios_CD_J.bin", [5], "amiga"));
        await http.Api("POST", "preference/bioses", Upload("kick34005.A500", [6], "amiga"));
        await http.Api("POST", "preference/bioses", Upload("syscard3.pce", [7], "pcengine"));
        var posted = new[] { new { fileName = "bios_CD_U.bin", fileId = "bioses/segacd/user.bin" } };
        var preference = await http.Api("POST", "preference", new
        {
            ui = new { platforms = Games.Select(g => g.Platform) },
            emulator = new { platform = new { segacd = new { bioses = posted } } }
        });
        var settings = preference.GetProperty("emulator").GetProperty("platform");
        Assert.Equal("kick34005.A500", settings.GetProperty("amiga600").GetProperty("bioses").Single().Text("fileName"));
        Assert.Equal("syscard3.pce", settings.GetProperty("pcengine").GetProperty("bioses").Single().Text("fileName"));
        var list = await http.Get("roms");
        foreach (var file in new[] { "Region.chd", "Disc.chd", "Opera.chd", "Front.chd" })
        {
            var rom = list.Rom(file);
            var platform = settings.GetProperty(rom.Text("platform"));
            Assert.Empty(platform.GetProperty("bioses").EnumerateArray());
            var blocked = await http.Api("POST", "launch_records", Form(("rom", rom.Text("id")), ("core", platform.Text("core"))), 422);
            Assert.Contains("Missing mounted BIOS", blocked.Text("message"));
        }
        foreach (var (file, bios) in new[] { ("Regional.chd", "bios_CD_J.bin"), ("Tagged (USA).chd", "bios_CD_U.bin") })
            await http.Error("POST", "launch_records", 422, "Missing mounted BIOS: " + bios,
                Form(("rom", list.Rom(file).Text("id")), ("core", "picodrive")));
        await http.Api("POST", "launch_records", Form(("rom", list.Rom("Orbit.chd").Text("id")), ("core", "yabause")));
        Assert.Equal("Orbit.chd", (await http.Get("launch_records")).GetProperty("roms").Single().Text("fileName"));

        foreach (var (file, core, alternate) in new[] { ("Pulse.crt", "vice_x64sc", "vice_x64"), ("Region.chd", "genesis_plus_gx", "picodrive") })
        {
            var rom = list.Rom(file);
            var id = rom.Text("id");
            var page = $"/library/platform/{rom.Text("platform")}/rom/{file}?rom_id={id}";
            await http.Api("PUT", $"preference/roms/{id}/core", new { core = alternate });
            Assert.Equal(alternate, (await http.Page(page)).Text("core"));
            Assert.Equal(core, (await other.Page(page)).Text("core"));
            await http.Error("PUT", $"preference/roms/{id}/core", 422,
                "Emulator choice is not available for this game", new { core = "vice_xvic" });
        }
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task AmbiguousArchivesTracksAndPlaylistsStayIndexedWithoutLaunchOrDiscAccess()
    {
        static byte[] Zip(params string[] names)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
                foreach (var name in names)
                {
                    using var payload = zip.CreateEntry(name).Open();
                    if (!name.EndsWith('/')) payload.WriteByte(1);
                }
            return bytes.ToArray();
        }

        await using var site = new TestSite(mounted: true);
        var safe = Zip("./", "./Folder/Signal.VEC", "readme.txt", "__MACOSX/._Signal.VEC");
        site.Source("roms/vectrex/Single.ZIP", safe);
        site.Source("roms/vectrex/Ambiguous.zip", Zip("first.vec", "second.bin"));
        site.Source("roms/vectrex/Traversal.zip", Zip("../escape.vec"));
        site.Source("roms/vectrex/Discs.zip", Zip("Track.bin", "Tracks.cue"));
        site.Source("roms/nds/Nested.zip", Zip("folder/one.nds", "two.zip"));
        site.Source("roms/nds/Empty.zip", Zip("readme.txt"));
        site.Source("roms/c64/Corrupt.zip", [9]);
        site.Source("roms/segacd/Track.bin", [1]);
        site.Source("roms/segacd/Sheet.cue", "FILE \"Track.bin\" BINARY"u8.ToArray());
        site.Source("roms/segacd/Discs.m3u", "One.chd\nTwo.chd"u8.ToArray());
        site.Source("roms/pcenginecd/Wrong.iso", [2]);
        site.Source("roms/neogeocd/Archive.zip", Zip("disc.chd"));
        site.Source("roms/atarijaguar/Track.bin", [3]);
        site.Source("roms/3do/Parts.m3u8", [4]);
        site.Source("roms/saturn/Extra.ccd", [5]);
        var before = site.SourceSnapshot();
        var status = await site.StartIndexedAsync();
        Assert.Equal(14, status.GetProperty("unsupported").GetInt32());
        using var http = site.Client();
        await http.Api("POST", "preference", new { ui = new { platforms = Games.Select(g => g.Platform) } });
        var list = await http.Get("roms");
        await http.Bytes(FileUrl(list.Rom("Single.ZIP").Text("fileId")), safe);
        foreach (var rom in list.GetProperty("roms").EnumerateArray().Where(r => r.Text("fileName") != "Single.ZIP"))
        {
            var source = rom.GetProperty("mountedSource");
            var reason = source.Text("unsupportedReason");
            Assert.DoesNotContain("PlayStation", reason);
            Assert.False(source.TryGetProperty("playlist", out _));
            var core = Games.Single(game => game.Platform == rom.Text("platform")).Core;
            var id = rom.Text("id");
            await http.Error("POST", "launch_records", 422, reason, Form(("rom", id), ("core", core)));
            await http.Error("GET", $"roms/{id}/content", 422, reason);
        }
        var playlist = list.Rom("Discs.m3u");
        await http.Error("GET", $"roms/{playlist.Text("id")}/discs/1?revision={playlist.GetProperty("mountedSource").Text("revision")}",
            404, "Mounted playlist not found");
        Assert.Empty((await http.Get("launch_records")).GetProperty("roms").EnumerateArray());
        Assert.Equal(before, site.SourceSnapshot());
    }
}
