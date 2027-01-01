using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Service = EsWe.Service;

namespace EsWe.Tests;

public sealed class MountedRestore
{
    private static string Cover(JsonElement rom) =>
        FileUrl(rom.GetProperty("mountedSource").GetProperty("esde").GetProperty("media").Single().Text("fileId"));

    [Fact]
    public async Task RestoreReadsNewChangedAndUncachedMediaButNotUnchangedCoversOrVideos()
    {
        await using var site = new TestSite(mounted: true);
        foreach (var name in new[] { "Stable", "Replaced", "Uncached", "Added" })
            site.Source($"roms/nes/{name}.nes", [1]);
        site.Source("media/nes/covers/Stable.png", Png);
        byte[] video = [0x1a, 0x45, 0xdf, 0xa3, .. "webm-stable"u8];
        site.Source("media/nes/videos/Stable.webm", video);
        var replaced = site.Source("media/nes/covers/Replaced.png", Png);
        site.Source("media/nes/covers/Uncached.png", Png);
        await site.StartIndexedAsync();
        using var first = site.Client();
        var original = await first.Get("roms");
        await site.StopAsync();

        var modified = File.GetLastWriteTimeUtc(replaced);
        File.Move(site.Source("replacement", new byte[Png.Length]), replaced, overwrite: true);
        File.SetLastWriteTimeUtc(replaced, modified);
        site.Source("media/nes/covers/Added.png", Png);
        site.Sql("""
            UPDATE roms SET mounted_source=json_set(mounted_source, '$.esde.media[0].fileId', 1,
                '$.esde.media[0].path', '../Replaced.png') WHERE file_name='Uncached.nes'
            """);

        var marker = site.Source("marker", [0]);
        using var watcher = new FileSystemWatcher(site.Sources)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastAccess
        };
        var reads = new ConcurrentQueue<string>();
        var drained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watcher.Changed += (_, change) =>
        {
            reads.Enqueue(Path.GetFileName(change.FullPath));
            if (change.FullPath == marker) drained.TrySetResult();
        };
        watcher.EnableRaisingEvents = true;
        var status = await site.StartIndexedAsync();
        // Flush earlier access events before issuing any requests for media bytes.
        File.ReadAllBytes(marker);
        await drained.Task.WaitAsync(TimeSpan.FromSeconds(5));
        watcher.EnableRaisingEvents = false;
        Assert.Contains("Added.png", reads);
        Assert.Contains("Replaced.png", reads);
        Assert.Contains("Uncached.png", reads);
        Assert.DoesNotContain("Stable.png", reads);
        Assert.DoesNotContain("Stable.webm", reads);
        Assert.DoesNotContain(reads, name => name.EndsWith(".nes", StringComparison.Ordinal));
        Assert.Contains(status.GetProperty("warnings").EnumerateArray(), warning => warning.GetString()!.Contains("media"));

        using var reader = site.Client("other");
        var restored = await reader.Get("roms");
        restored.Rom("Stable.nes").Is(original.Rom("Stable.nes"));
        restored.Rom("Uncached.nes").GetProperty("mountedSource").Is(original.Rom("Uncached.nes").GetProperty("mountedSource"));
        Assert.False(restored.Rom("Replaced.nes").GetProperty("mountedSource").TryGetProperty("esde", out _));
        await reader.Error("GET", Cover(original.Rom("Replaced.nes")), 404, "File not found");
        await reader.Bytes(Cover(restored.Rom("Added.nes")), Png);
        var media = restored.Rom("Stable.nes").GetProperty("mountedSource").GetProperty("esde").GetProperty("media");
        await reader.Bytes(FileUrl(media[0].Text("fileId")), Png, "image/png");
        await reader.Bytes(FileUrl(media[1].Text("fileId")), video, "video/webm");
    }

    [Fact]
    public async Task MediaProgressCountsCompletedDesktopSystemsNotTitlesOrCanonicalPlatforms()
    {
        await using var site = new TestSite(mounted: true);
        var paths = new[] { "nes/One.nes", "nes/Two.nes", "famicom/Three.nes" };
        var games = new List<(string FileId, string Platform, JsonObject Source)>();
        foreach (var path in paths)
        {
            var rom = site.Source("roms/" + path, [1]);
            site.Source($"media/{Path.GetDirectoryName(path)}/covers/{Path.GetFileNameWithoutExtension(path)}.png", Png);
            games.Add((Service.MountedLibrary.FileId("roms", path), "nes",
                new JsonObject { ["path"] = path, ["revision"] = Service.MountedFs.Stat(rom).Revision }));
        }
        var index = new Service.EsdeIndex(new Service.EsWeOptions
        {
            EnableSharedRomLibrary = true,
            DataDirectory = site.Data,
            SharedRomDirectory = site.Settings["SHARED_ROM_DIRECTORY"],
            EsdeMediaDirectory = site.Settings["ESDE_MEDIA_DIRECTORY"]
        });
        var reports = new List<(int Completed, int Total, int Matched)>();
        index.Scan(games, progress: (completed, total) =>
            reports.Add((completed, total, paths.Count(path => index.Lookup(path) != null))));
        Assert.Equal([(0, 2, 0), (1, 2, 2), (2, 2, 3)], reports);
    }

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
    public async Task LegacyPcEngineAliasesWaitForExplicitScanThenKeepIdentityEditsHistoryAndHiddenState()
    {
        await using var site = new TestSite(mounted: true) { Prefix = "/games" };
        site.Source("roms/SuperGrafx/Shelf/Old.pce", [1]);
        site.Source("roms/SuperGrafx/Hidden.pce", [2]);
        site.Source("roms/pcenginecd/Disc.chd", [3]);
        site.Source("roms/tg16/Base.pce", [4]);
        site.Source("roms/amiga1200/Set.m3u/Set (Disk 1 of 2).adf", [5]);
        site.Source("roms/amiga1200/Set.m3u/Set (Disk 2 of 2).adf", [6]);
        site.Source("gamelists/pcenginecd/gamelist.xml",
            "<gameList><game><path>./Disc.cue</path><name>From desktop</name></game></gameList>"u8.ToArray());
        site.Source("media/pcenginecd/covers/Disc.png", Png);
        await site.StartIndexedAsync();
        using var original = site.Client();
        var card = (await original.Page("/library/platform/supergrafx")).Rom("Shelf/Old.pce");
        var disc = (await original.Page("/library/platform/pcenginecd")).Rom("Disc.chd");
        var id = card.Text("id");
        await original.Api("PATCH", $"roms/{id}", Form(("gameName", "Personal correction")));
        var cover = (await original.Api("POST", $"roms/{id}/boxart", Upload("cover.png", Png, null))).GetString()!;
        await original.Api("POST", "favorites", new { romId = id });
        await site.StopAsync();

        site.Sql("""
            UPDATE roms SET platform='pcengine' WHERE platform IN ('supergrafx', 'pcenginecd');
            UPDATE roms SET status=0 WHERE file_name='Hidden.pce';
            UPDATE roms SET game_name='Stale HuCard match', mounted_source=json_set(mounted_source,
                '$.metadata','ready', '$.unsupportedReason','Not a cartridge') WHERE file_name='Disc.chd';
            INSERT INTO launch_records (id,user_id,rom_id,core,platform,created_at,updated_at)
                VALUES ('prior','owner',$id,'mednafen_pce_fast','pcengine',1,1);
            INSERT INTO user_preferences (id,user_id,ui,created_at,updated_at)
                VALUES ('prior','owner','{"platforms":["amiga","pcengine"]}',1,1);
            """, ("$id", id));
        site.Source("roms/nds/New.nds", [7]);
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var http = site.Client();
        Assert.Empty((await http.Page("/library/platform/nds")).GetProperty("roms").EnumerateArray());
        Assert.Equal("pcengine", (await http.Get($"roms/{id}")).Text("platform"));
        Assert.Equal("Not a cartridge", (await http.Get($"roms/{disc.Text("id")}")).GetProperty("mountedSource").Text("unsupportedReason"));
        var selection = new[] { "amiga", "pcengine", "amiga1200" };
        (await http.Get("preference")).GetProperty("ui").GetProperty("platforms").Is(selection);

        await http.Api("POST", "mounted-library");
        (await http.Get("preference")).GetProperty("ui").GetProperty("platforms").Is(selection);
        var baseGames = await http.Get("roms");
        Assert.Equal(2, baseGames.GetProperty("roms").GetArrayLength());
        Assert.Equal("pcengine", baseGames.Rom("Base.pce").Text("platform"));
        Assert.Equal("amiga1200", baseGames.Rom("Set.m3u/Set.m3u").Text("platform"));
        var hidden = (await http.Get("mounted-library/hidden")).Single();
        Assert.Equal("supergrafx", hidden.Text("platform"));
        await http.Error("GET", $"roms/{hidden.Text("id")}", 404, "ROM not found");
        await http.Api("POST", "preference", new { ui = new { platforms = new[] { "supergrafx", "pcenginecd", "nds" } } });
        var games = await http.Get("roms");
        Assert.Equal("nds", games.Rom("New.nds").Text("platform"));
        var updated = games.Rom("Shelf/Old.pce");
        Assert.Equal(id, updated.Text("id"));
        Assert.Equal(card.Text("fileId"), updated.Text("fileId"));
        Assert.Equal("Personal correction", updated.Text("gameName"));
        Assert.Equal(cover, updated.Text("gameBoxartFileIds"));
        await http.Bytes(FileUrl(cover), Png);
        var history = (await http.Get("launch_records")).GetProperty("roms").Single();
        Assert.Equal(id, history.Text("id"));
        Assert.Equal("supergrafx", history.Text("platform"));
        Assert.True(history.GetProperty("isFavorite").GetBoolean());
        var migrated = games.Rom("Disc.chd");
        Assert.Equal(disc.Text("id"), migrated.Text("id"));
        Assert.Equal("pcenginecd", migrated.Text("platform"));
        Assert.False(migrated.GetProperty("mountedSource").TryGetProperty("unsupportedReason", out _));
        Assert.Equal("From desktop", migrated.Text("gameName"));
        await http.Bytes(Cover(migrated), Png);
        var old = $"/library/platform/pcengine/rom/Shelf%2FOld.pce?rom_id={id}";
        var current = old.Replace("/pcengine/", "/supergrafx/");
        (await http.Page(old)).Is(new { redirect = site.Prefix + current });
        await http.Redirect(old[1..], site.Prefix + current);
        Assert.Equal("geargrafx", (await http.Page(current)).Text("core"));
        await http.Page(old.Replace("/pcengine/", "/amiga/"), 404);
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
        Assert.False(failed.TryGetProperty("scanProgress", out _));
        Assert.False(failed.TryGetProperty("restoring", out _));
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
