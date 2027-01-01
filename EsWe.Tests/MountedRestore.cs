using System.Xml.Linq;

namespace EsWe.Tests;

public sealed class MountedRestore
{
    private static string Cover(JsonElement rom) =>
        FileUrl(rom.GetProperty("mountedSource").GetProperty("esde").GetProperty("media").Single().Text("fileId"));

    [Fact]
    public async Task ManualRestartRefreshesBiosAndDesktopFilesButOnlyAdminScanDiscoversNewRoms()
    {
        await using var site = new TestSite(mounted: true);
        foreach (var name in new[] { "Beacon.nes", "Secret.nes", "Twin.nes", "Twin.zip" })
            site.Source("roms/famicom/" + name, Cartridge());
        foreach (var name in new[] { "Beacon", "Secret", "Twin" })
            site.Source($"media/famicom/covers/{name}.png", Png);
        site.Source("gamelists/famicom/gamelist.xml", """
            <gameList>
              <game><path>./Beacon.nes</path><name>Before</name></game>
              <game><path>./Twin.nes</path><name>Removed</name></game>
            </gameList>
            """u8.ToArray());
        await site.StartIndexedAsync();
        using var first = site.Client();
        var games = await first.Get("roms");
        var beacon = games.Rom("Beacon.nes");
        var hiddenCover = Cover(games.Rom("Secret.nes"));
        await first.Api("PATCH", $"roms/{beacon.Text("id")}", Form(("gameName", "Before"), ("gameDeveloper", "Local")));
        await site.StopAsync();

        site.Sql("UPDATE roms SET status=0 WHERE file_name IN ('Secret.nes', 'Twin.zip')");
        site.Source("roms/famicom/New.nes", [1]);
        site.Source("bios/Odyssey2/O2ROM.BIN", [2, 3]);
        site.Source("media/famicom/covers/Beacon.png", [.. Png, 4]);
        site.Source("gamelists/famicom/gamelist.xml", """
            <gameList>
              <game><path>./Beacon.nes</path><name>After</name><developer>Desktop</developer></game>
              <game><path>./Secret.nes</path><name>Hidden</name></game>
              <game><path>./New.nes</path><name>New</name></game>
            </gameList>
            """u8.ToArray());
        var before = site.SourceSnapshot();
        var restored = await site.StartIndexedAsync();
        Assert.Equal(2, restored.GetProperty("indexed").GetInt32());
        Assert.Equal(1, restored.GetProperty("biosCount").GetInt32());
        using var reader = site.Client("other");
        var saved = await reader.Get("roms");
        var updated = saved.Rom("Beacon.nes");
        Assert.Equal(beacon.Text("id"), updated.Text("id"));
        Assert.Equal("After", updated.Text("gameName"));
        Assert.Equal("Local", updated.Text("gameDeveloper"));
        Assert.False(saved.Rom("Twin.nes").GetProperty("mountedSource").TryGetProperty("esde", out _));
        await reader.Bytes(Cover(updated), [.. Png, 4], "image/png");
        await reader.Error("GET", Cover(beacon), 404, "File not found");
        await reader.Error("GET", hiddenCover, 404, "File not found");
        var bios = (await reader.Get("preference")).GetProperty("emulator").GetProperty("platform")
            .GetProperty("odyssey2").GetProperty("bioses").Single();
        await reader.Bytes(FileUrl(bios.Text("fileId")), [2, 3]);
        using var xml = await reader.Request("GET", "api/v1/mounted-library/gamelists/famicom/gamelist.xml");
        var list = XElement.Parse(await xml.Content.ReadAsStringAsync());
        Assert.Equal("After", Assert.Single(list.Elements()).Element("name")?.Value);

        using var admin = site.Client();
        var scanned = await admin.Api("POST", "mounted-library");
        Assert.Equal(3, scanned.GetProperty("indexed").GetInt32());
        Assert.Equal("New", (await reader.Get("roms")).Rom("New.nes").Text("gameName"));
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task RestoreKeepsGroupedDiscsAndRechecksRevisionsOnReadWithoutRewritingUnchangedRows()
    {
        await using var site = new TestSite(mounted: true);
        const string first = "roms/amiga/Night.m3u/Night (Disk 1 of 2).adf";
        site.Source(first, [1]);
        site.Source("roms/amiga/Night.m3u/Night (Disk 2 of 2).adf", [2]);
        site.Source("media/amiga/covers/Night.png", Png);
        site.Source("gamelists/amiga/gamelist.xml", """
            <gameList>
              <game><path>./Night.m3u</path><name>Night</name></game>
              <game><path>./Night.m3u/Night (Disk 1 of 2).adf</path><name>Disc</name></game>
            </gameList>
            """u8.ToArray());
        await site.StartIndexedAsync();
        using var original = site.Client();
        var game = (await original.Get("roms")).GetProperty("roms").Single();
        await original.Bytes(Cover(game), Png);
        await site.StopAsync();

        site.Source(first, [3, 4]);
        site.Source("roms/nes/Not%2FaPath.nes", [5]);
        site.Sql("""
            CREATE TRIGGER reject_write BEFORE UPDATE OF mounted_source ON roms
            BEGIN SELECT RAISE(ABORT, 'unchanged projection was rewritten'); END;
            """);
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var reader = site.Client("other");
        (await reader.Get("roms")).GetProperty("roms").Single().Is(game);
        const string changed = "Mounted file changed; rescan the mounted library before loading";
        var revision = game.GetProperty("mountedSource").GetProperty("playlist").Text("revision");
        await reader.Error("GET", Cover(game), 409, changed);
        await reader.Error("GET", $"roms/{game.Text("id")}/discs/2?revision={revision}", 409, changed);
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task FailedDesktopRefreshRollsBackAllProjections()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/First.nes", [1]);
        site.Source("roms/nes/Second.nes", [2]);
        await site.StartIndexedAsync();
        await site.StopAsync();
        site.Source("gamelists/nes/gamelist.xml", """
            <gameList>
              <game><path>./First.nes</path><name>First</name></game>
              <game><path>./Second.nes</path><name>Second</name></game>
            </gameList>
            """u8.ToArray());
        const string projected = "SELECT count(*) FROM roms WHERE json_extract(mounted_source, '$.esde') IS NOT NULL";
        site.Sql($"""
            CREATE TRIGGER reject_second BEFORE UPDATE OF mounted_source ON roms WHEN ({projected}) = 1
            BEGIN SELECT RAISE(ABORT, 'second projection rejected'); END;
            """);
        await site.StartAsync();
        var failed = await site.WaitForInitialScanAsync();
        Assert.Contains("second projection rejected", failed.Text("error"));
        Assert.Equal(0L, site.Sql(projected));
        site.Sql("DROP TRIGGER reject_second");
        using var admin = site.Client();
        await admin.Api("POST", "mounted-library");
        Assert.Equal(2L, site.Sql(projected));
    }

    [Fact]
    public async Task InvalidSavedRevisionFallsBackToInitialDiscovery()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/Existing.nes", [1]);
        await site.StartIndexedAsync();
        await site.StopAsync();
        site.Sql("UPDATE roms SET mounted_source=json_set(mounted_source, '$.revision', 'invalid')");
        site.Source("roms/nes/New.nes", [2]);
        var scan = await site.StartIndexedAsync();
        Assert.Equal(2, scan.GetProperty("indexed").GetInt32());
        using var reader = site.Client();
        var game = (await reader.Get("roms")).Rom("Existing.nes");
        await reader.Bytes(FileUrl(game.Text("fileId")), [1]);
    }
}
