using System.IO.Compression;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Service = EsWe.Service;

namespace EsWe.Tests;

public sealed class EsdeOverlay
{
    private const string Diff = "mounted-library/esde/diff";
    private const string Export = "mounted-library/esde/export.zip";
    private const string Stem = "Shelf/灯 & Light";
    private static readonly byte[] Video = [0x1a, 0x45, 0xdf, 0xa3, .. "webm-original-test"u8];

    [Fact]
    public void GamelistRoundTripPreservesRelativePathsAndPublicMetadataOnly()
    {
        static (string Path, JsonObject Metadata) Read(byte[] xml)
        {
            using var stream = new MemoryStream(xml);
            var games = new List<(string, JsonObject)>();
            Service.EsdeGamelist.Read(stream, (path, fields) => games.Add((path, fields)));
            return Assert.Single(games);
        }

        var original = Read("""
            <gameList><game id="PRIVATE-ID">
              <path>./Shelf/灯 &amp; Light.NES</path><name>Étoile &amp; &lt;夜&gt;</name>
              <genre>Puzzle;Music</genre><players>1-4</players><releasedate>19980601T231500</releasedate>
              <favorite>true</favorite><lastplayed>PRIVATE-TIME</lastplayed><image>file:///PRIVATE-PATH</image>
            </game></gameList>
            """u8.ToArray());
        Assert.Equal(Stem + ".NES", original.Path);
        JsonSerializer.SerializeToElement(original.Metadata).Is(new
        {
            gameName = "Étoile & <夜>",
            gameGenres = "Puzzle,Music",
            gamePlayers = 4,
            gameReleaseDate = new DateTimeOffset(1998, 6, 1, 23, 15, 0, TimeSpan.Zero).ToUnixTimeMilliseconds()
        });

        var bytes = Service.EsdeGamelist.Write([original]);
        var xml = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("PRIVATE", xml);
        var game = Assert.Single(XElement.Parse(xml).Elements("game"));
        Assert.Empty(game.Attributes());
        Assert.Equal(["genre", "name", "path", "players", "releasedate"],
            game.Elements().Select(field => field.Name.LocalName).Order(StringComparer.Ordinal));
        Assert.Equal("./" + original.Path, game.Element("path")!.Value);
        var roundTrip = Read(bytes);
        Assert.Equal(original.Path, roundTrip.Path);
        Assert.True(JsonNode.DeepEquals(original.Metadata, roundTrip.Metadata));
    }

    private static string Data(TestSite site, string relative, byte[] bytes)
    {
        var path = Path.Join(site.Data, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Media(JsonElement rom, string kind) =>
        rom.GetProperty("mountedSource").GetProperty("esde").GetProperty("media").EnumerateArray()
            .Single(entry => entry.Text("kind") == kind).Text("fileId");

    private static async Task<Dictionary<string, byte[]>> Download(HttpClient http, string query = "")
    {
        using var response = await http.Request("GET", "api/v1/" + Export + query);
        response.Private();
        Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        using var zip = new ZipArchive(await response.Content.ReadAsStreamAsync(), ZipArchiveMode.Read);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            using var stream = entry.Open();
            var bytes = new byte[entry.Length];
            await stream.ReadExactlyAsync(bytes);
            files.Add(entry.FullName, bytes);
        }
        return files;
    }

    [Fact]
    public async Task OfflineDiffAndZipUseTheSameVisibleAliasFilesAndMergedDesktopFields()
    {
        await using var site = new TestSite(mounted: true) { Prefix = "/library/test" };
        const string list = "gamelists/Famicom/gamelist.xml";
        const string cover = $"downloaded_media/Famicom/covers/{Stem}.png";
        const string video = $"downloaded_media/Famicom/videos/{Stem}.webm";
        site.Source($"roms/Famicom/{Stem}.NES", [1]);
        site.Source("roms/Famicom/Second.nes", [2]);
        site.Source("roms/Famicom/Hidden.nes", [3]);
        site.Source("roms/nes/Third.nes", [4]);
        site.Source(list, """
            <alternativeEmulator><label>PRIVATE-EMULATOR</label></alternativeEmulator>
            <gameList>
              <game><path>./Shelf/灯 &amp; Light.zip</path><name>Previous</name><publisher>House</publisher>
              <desc>Original &amp; safe</desc><playcount>54</playcount><lastplayed>PRIVATE-DATE</lastplayed></game>
              <game><path>./Second.nes</path><name>Untouched</name><developer>Studio</developer></game>
              <game><path>./Hidden.nes</path><name>PRIVATE-HIDDEN</name></game>
            </gameList>
            """u8.ToArray());
        site.Source($"media/Famicom/covers/{Stem}.png", Png);
        site.Source($"media/Famicom/screenshots/{Stem}.png", Png);
        site.Source($"media/Famicom/marquees/{Stem}.png", Png);
        Data(site, list, """
            <gameList>
              <game id="PRIVATE-ID"><path>./Shelf/灯 &amp; Light.NES</path><name>Night &amp; Day</name>
              <publisher> </publisher><favorite>true</favorite><image>file:///PRIVATE-IMAGE</image></game>
              <game><path>./Hidden.nes</path><name>PRIVATE-OVERLAY</name></game>
              <game><path>./Absent.nes</path><name>PRIVATE-UNINDEXED</name></game>
              <game><path>../Escape.nes</path><name>PRIVATE-ESCAPE</name></game>
            </gameList>
            """u8.ToArray());
        Data(site, "gamelists/nes/gamelist.xml",
            "<gameList><game><path>./Third.nes</path><name>Other alias</name></game></gameList>"u8.ToArray());
        var replacement = Png.ToArray();
        replacement[^1] ^= 1;
        var overlayCover = Data(site, cover, replacement);
        Data(site, video, Video);
        Data(site, $"downloaded_media/Famicom/marquees/{Stem}.png", Png);
        Data(site, "downloaded_media/Famicom/covers/Hidden.png", Png);
        Data(site, "downloaded_media/Famicom/covers/Absent.png", Png);
        Data(site, "downloaded_media/Famicom/private.txt", "PRIVATE-FILE"u8.ToArray());
        Data(site, "private-settings.json", "PRIVATE-CREDENTIAL"u8.ToArray());
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var admin = site.Client();
        using var other = site.Client("other");
        using var guest = site.Client(null);
        site.Sql("UPDATE roms SET status=0 WHERE file_name='Hidden.nes'");
        foreach (var endpoint in new[] { Diff, Export })
        {
            await guest.Error("GET", endpoint, 400, "Unauthorized");
            await other.Error("GET", endpoint, 403, "Forbidden");
            await admin.Invalid("GET", endpoint + "?system=..%2Fnes", field: "system");
        }

        var rom = (await other.Get("roms")).Rom(Stem + ".NES");
        Assert.Equal("nes", rom.Text("platform"));
        Assert.Equal("Night & Day", rom.Text("gameName"));
        Assert.Equal("House", rom.Text("gamePublisher"));
        Assert.Equal("Original & safe", rom.Text("gameDescription"));
        var old = FileUrl(Media(rom, "covers"));
        await other.Bytes(old, replacement, "image/png");
        await other.Bytes(FileUrl(Media(rom, "screenshots")), Png, "image/png");
        await Ranges(other, FileUrl(Media(rom, "videos")), Video);

        using var diff = await admin.Request("GET", "api/v1/" + Diff + "?system=Famicom");
        diff.Private();
        var changes = JsonElement.Parse(await diff.Content.ReadAsByteArrayAsync()).GetProperty("files");
        var files = await Download(admin, "?system=Famicom");
        Assert.Equal([cover, video, list], files.Keys);
        Assert.Equal(replacement, files[cover]);
        Assert.Equal(Video, files[video]);
        changes.Is(new[]
        {
            new { path = cover, change = "modified", bytes = replacement.Length },
            new { path = video, change = "added", bytes = Video.Length },
            new { path = list, change = "modified", bytes = files[list].Length }
        });
        const string preview = "?system=Famicom&preview=1";
        await other.Error("GET", Diff + preview, 403, "Forbidden");
        using var detailed = await admin.Request("GET", "api/v1/" + Diff + preview);
        detailed.Private();
        var rows = JsonElement.Parse(await detailed.Content.ReadAsByteArrayAsync()).GetProperty("files");
        rows.Is(new object[]
        {
            new
            {
                path = cover, change = "modified", bytes = replacement.Length,
                media = new { kind = "covers", fileId = Media(rom, "covers") }
            },
            new
            {
                path = video, change = "added", bytes = Video.Length,
                media = new { kind = "videos", fileId = Media(rom, "videos") }
            },
            new
            {
                path = list, change = "modified", bytes = files[list].Length, changedGames = 1,
                games = new[]
                {
                    new
                    {
                        path = Stem + ".NES",
                        fields = new[] { new { field = "gameName", before = "Previous", after = "Night & Day" } }
                    }
                }
            }
        });
        (await admin.Get(Diff + "?system=Famicom&preview=0")).GetProperty("files").Is(changes);
        Assert.Equal(files[list], (await Download(admin, preview))[list]);
        var xml = Encoding.UTF8.GetString(files[list]);
        Assert.DoesNotContain("PRIVATE", xml);
        Assert.DoesNotContain("playcount", xml);
        Assert.DoesNotContain("favorite", xml);
        var root = XElement.Parse(xml);
        Assert.Equal("gameList", root.Name.LocalName);
        var games = root.Elements("game").ToDictionary(game => game.Element("path")!.Value);
        Assert.Equal(2, games.Count);
        var merged = games[$"./{Stem}.NES"];
        Assert.Equal("Night & Day", merged.Element("name")!.Value);
        Assert.Equal("House", merged.Element("publisher")!.Value);
        Assert.Equal("Original & safe", merged.Element("desc")!.Value);
        Assert.Equal("Untouched", games["./Second.nes"].Element("name")!.Value);
        Assert.Equal("Studio", games["./Second.nes"].Element("developer")!.Value);
        await Ranges(other, "mounted-library/" + list, files[list]);
        Assert.Equal("gamelists/nes/gamelist.xml", Assert.Single(await Download(admin, "?system=nes")).Key);
        Assert.Equal(4, (await Download(admin)).Count);
        Assert.Empty(await Download(admin, "?system=famicom"));
        File.WriteAllBytes(overlayCover, [.. replacement, 0]);
        await other.Error("GET", old, 409, "ES-DE media changed; rescan the mounted library");
        await admin.Error("GET", Diff, 409, "ES-DE media changed; rescan the mounted library");
        File.Delete(overlayCover);
        await admin.Api("POST", "mounted-library");
        await other.Error("GET", old, 404, "File not found");
        await other.Bytes(FileUrl(Media(await other.Get("roms/" + rom.Text("id")), "covers")), Png);
        site.Sql("UPDATE roms SET status=0 WHERE id=$id", ("$id", rom.Text("id")));
        Assert.Empty(await Download(admin, "?system=Famicom"));
        Assert.Empty((await admin.Get(Diff + preview)).GetProperty("files").EnumerateArray());
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task PreviewCountsAllVisibleEditsButOnlyShowsBoundedPublicFieldDifferences()
    {
        await using var site = new TestSite(mounted: true);
        const string path = "gamelists/nes/gamelist.xml";
        site.Source(path, """
            <gameList>
              <game><path>./Nested/0.nes</path><name>Unchanged</name><developer>/home/PRIVATE/path</developer>
                <releasedate>19990102T000000</releasedate><players>1-2</players><favorite>true</favorite></game>
              <game><path>./Nested/14.nes</path><name>Same title</name></game>
            </gameList>
            """u8.ToArray());
        var list = new XElement("gameList");
        for (var i = 0; i < 15; i++)
        {
            site.Source($"roms/nes/Nested/{i}.nes", [1]);
            var game = new XElement("game", new XElement("path", $"./Nested/{i}.nes"));
            if (i == 0)
            {
                game.Add(new XElement("name", "Unchanged"), new XElement("developer", "Studio"),
                    new XElement("desc", new string('a', 198) + "🎮beyond the limit"),
                    new XElement("publisher", "https://example.invalid/PRIVATE?token=PRIVATE"),
                    new XElement("genre", "Puzzle;Music"), new XElement("players", "1-4"),
                    new XElement("releasedate", "20041015T000000"), new XElement("lastplayed", "PRIVATE"));
            }
            else game.Add(new XElement("name", i == 14 ? "Same title" : $"Title {i}"));
            list.Add(game);
        }
        Data(site, path, Encoding.UTF8.GetBytes(list.ToString()));
        await site.StartIndexedAsync();
        using var http = site.Client();
        var row = (await http.Get(Diff + "?preview=1")).GetProperty("files").Single();
        Assert.DoesNotContain("PRIVATE", row.GetRawText());
        Assert.Equal(14, row.GetProperty("changedGames").GetInt32());
        var games = row.GetProperty("games");
        Assert.Equal(12, games.GetArrayLength());
        var fields = games[0].GetProperty("fields").EnumerateArray().ToDictionary(field => field.Text("field"));
        Assert.Equal(["gameDescription", "gameDeveloper", "gameGenres", "gamePlayers", "gamePublisher", "gameReleaseDate"],
            fields.Keys.Order(StringComparer.Ordinal));
        fields["gameReleaseDate"].Is(new { field = "gameReleaseDate", before = "1999-01-02", after = "2004-10-15" });
        fields["gamePlayers"].Is(new { field = "gamePlayers", before = "2", after = "4" });
        fields["gameGenres"].GetProperty("before").Is(null);
        Assert.Equal("Puzzle,Music", fields["gameGenres"].Text("after"));
        Assert.Equal(new string('a', 198) + "…", fields["gameDescription"].Text("after"));
        games[1].GetProperty("fields").Single().Is(new { field = "gameName", before = (string?)null, after = "Title 1" });
    }

    [Fact]
    public async Task RestoredOverlayKeepsItsExportBaselineAndFallsBackWhenAnotherOverrideIsInvalid()
    {
        await using var site = new TestSite(mounted: true);
        const string cover = "downloaded_media/nes/covers/Beacon.png";
        site.Source("roms/nes/Beacon.nes", [1]);
        site.Source("media/nes/covers/Beacon.png", Png);
        site.Source("media/nes/screenshots/Beacon.png", Png);
        byte[] replacement = [.. Png, 7];
        Data(site, cover, replacement);
        var screenshot = Data(site, "downloaded_media/nes/screenshots/Beacon.png", replacement);
        await site.StartIndexedAsync();
        await site.StopAsync();

        File.WriteAllBytes(screenshot, "not an image"u8.ToArray());
        var status = await site.StartIndexedAsync();
        Assert.Contains(status.GetProperty("warnings").EnumerateArray(), item => item.GetString()!.Contains("media"));
        using var http = site.Client();
        var game = (await http.Get("roms")).Rom("Beacon.nes");
        await http.Bytes(FileUrl(Media(game, "covers")), replacement);
        await http.Bytes(FileUrl(Media(game, "screenshots")), Png);
        (await http.Get(Diff)).GetProperty("files").Single().Is(new { path = cover, change = "modified", bytes = replacement.Length });
        Assert.Equal(replacement, (await Download(http))[cover]);
    }

    [Fact]
    public async Task InvalidLinkedAndUnchangedOverlayFilesNeverBecomeExportChanges()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/Beacon.nes", [1]);
        site.Source("gamelists/nes/gamelist.xml", """
            <gameList><game><path>./Beacon.nes</path><name>Beacon</name><publisher>House</publisher></game></gameList>
            """u8.ToArray());
        var cover = site.Source("media/nes/covers/Beacon.png", Png);
        var list = Data(site, "gamelists/nes/gamelist.xml", "<!DOCTYPE gameList><gameList/>"u8.ToArray());
        Data(site, "downloaded_media/nes/covers/Beacon.png", "invalid image"u8.ToArray());
        var folder = Directory.CreateDirectory(Path.Join(site.Data, "downloaded_media/nes/screenshots"));
        File.CreateSymbolicLink(Path.Join(folder.FullName, "Beacon.png"), cover);
        var scan = await site.StartIndexedAsync();
        Assert.Contains(scan.GetProperty("warnings").EnumerateArray(), item => item.GetString()!.Contains("gamelist"));
        using var http = site.Client();
        var rom = (await http.Get("roms")).Rom("Beacon.nes");
        Assert.Equal("Beacon", rom.Text("gameName"));
        await http.Bytes(FileUrl(Media(rom, "covers")), Png);
        Assert.Single(rom.GetProperty("mountedSource").GetProperty("esde").GetProperty("media").EnumerateArray());
        File.WriteAllText(list, """
            <gameList><game><path>./Beacon.nes</path><name>Beacon</name><lastplayed>PRIVATE</lastplayed></game></gameList>
            """);
        await http.Api("POST", "mounted-library");
        Assert.Empty((await http.Get(Diff)).GetProperty("files").EnumerateArray());
        Assert.Empty(await Download(http));
        await site.StopAsync();
        site.Settings["ENABLE_SHARED_ROM_LIBRARY"] = "false";
        await site.StartAsync();
        using var disabled = site.Client();
        await disabled.Error("GET", Diff, 404, "Mounted library is not enabled");
        await disabled.Error("GET", Export, 404, "Mounted library is not enabled");
    }

    private static async Task Ranges(HttpClient http, string url, byte[] content)
    {
        foreach (var method in new[] { "GET", "HEAD" })
        {
            using var partial = await http.Request(method, "api/v1/" + url, null, 206, ("Range", "bytes=3-11"));
            partial.Private();
            Assert.Equal($"bytes 3-11/{content.Length}", partial.Content.Headers.ContentRange?.ToString());
            Assert.Equal(9, partial.Content.Headers.ContentLength);
            Assert.Equal(method == "GET" ? content[3..12] : [], await partial.Content.ReadAsByteArrayAsync());
            using var invalid = await http.Request(method, "api/v1/" + url, null, 416,
                ("Range", $"bytes={content.Length}-"));
            Assert.Equal($"bytes */{content.Length}", invalid.Content.Headers.ContentRange?.ToString());
        }
    }

    private sealed class OverlayHost : IAsyncDisposable
    {
        private readonly IHost host;
        internal Service.MountedLibrary Library { get; }

        internal OverlayHost(TestSite site)
        {
            var builder = Host.CreateEmptyApplicationBuilder(null);
            builder.Services.AddSingleton(new Service.EsWeOptions
            {
                EnableSharedRomLibrary = true,
                DataDirectory = site.Data,
                DatabasePath = site.Database,
                StorageDirectory = site.Storage,
                SharedRomDirectory = site.Settings["SHARED_ROM_DIRECTORY"],
                SharedBiosDirectory = site.Settings["SHARED_BIOS_DIRECTORY"],
                EsdeGamelistsDirectory = site.Settings.GetValueOrDefault("ESDE_GAMELISTS_DIRECTORY", ""),
                EsdeMediaDirectory = site.Settings.GetValueOrDefault("ESDE_MEDIA_DIRECTORY", ""),
                SharedRomScanInterval = 0
            });
            builder.Services.AddHttpClient();
            builder.Services.AddSingleton<Service.LibraryDb>();
            builder.Services.AddSingleton<Service.MountedLibrary>();
            builder.Services.AddHostedService(services => services.GetRequiredService<Service.MountedLibrary>());
            host = builder.Build();
            Library = host.Services.GetRequiredService<Service.MountedLibrary>();
        }

        internal async Task StartAsync()
        {
            await host.StartAsync();
            await Library.RescanAsync();
        }

        internal Service.RomRow Row(string fileName)
        {
            using var connection = Library.Db.Open();
            return connection.QuerySingle<Service.RomRow>("SELECT * FROM roms WHERE file_name = @fileName", new { fileName });
        }

        internal Task<Service.EsdeWriteResult> Apply(Service.RomRow rom, JsonObject? metadata,
            Service.EsdeAsset[] media, params string[] overwrite) =>
            Library.ApplyEsdeOverlayAsync(rom, metadata, media, overwrite.ToHashSet(), CancellationToken.None);

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            host.Dispose();
            using var connection = Library.Db.Open();
            SqliteConnection.ClearPool(connection);
        }
    }

    [Fact]
    public async Task SelectedFieldsSerializeAcrossWritesWithoutChangingConventionalSourcesOrSqliteEdits()
    {
        await using var site = new TestSite(mounted: true);
        site.Settings.Remove("ESDE_GAMELISTS_DIRECTORY");
        site.Settings.Remove("ESDE_MEDIA_DIRECTORY");
        site.Source($"roms/famicom/{Stem}.nes", [1]);
        site.Source("roms/famicom/Next.nes", [2]);
        site.Source("roms/nes/Solo.nes", [3]);
        var original = """
            <gameList><game><path>./Shelf/灯 &amp; Light.nes</path><name>Source</name>
            <publisher>Old</publisher><developer>Original</developer><favorite>true</favorite></game></gameList>
            """u8.ToArray();
        var source = Data(site, "esde-gamelists/famicom/gamelist.xml", original);
        var before = site.SourceSnapshot();
        var xml = Path.Join(site.Data, "gamelists/famicom/gamelist.xml");
        var released = new DateTimeOffset(1998, 6, 1, 23, 15, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        await using (var local = new OverlayHost(site))
        {
            await local.StartAsync();
            site.Sql("""
                UPDATE roms SET game_developer='Correction', game_description='SQLite description',
                  mounted_source=json_set(mounted_source, '$.metadata', 'manual', '$.artwork', 'manual',
                  '$.manualMetadataFields', json_array('gameDeveloper','gamePublisher'))
                WHERE file_name = $name
                """, ("$name", Stem + ".nes"));
            var first = local.Row(Stem + ".nes");
            var next = local.Row("Next.nes");
            var solo = local.Row("Solo.nes");
            var result = await local.Apply(first, new JsonObject
            {
                ["gameName"] = "Not a replacement",
                ["gameDeveloper"] = "Not a correction",
                ["gamePublisher"] = "Not a manual clear",
                ["gameGenres"] = "Puzzle;Music",
                ["gameDescription"] = "Not a database replacement",
                ["gameReleaseDate"] = released,
                ["gamePlayers"] = 3,
                ["lastplayed"] = "PRIVATE",
                ["image"] = "file:///PRIVATE"
            }, [new("covers", ".png", Png), new("videos", ".webm", Video)], "covers");
            Assert.Equal(["metadata", "videos"], result.Written);
            Assert.Equal(["covers"], result.Skipped);
            var partial = XElement.Load(xml).Element("game")!;
            Assert.Equal(["path", "genre", "releasedate", "players"], partial.Elements().Select(field => field.Name.LocalName));
            Assert.Equal("./" + Stem + ".nes", partial.Element("path")!.Value);
            Assert.Equal("19980601T231500", partial.Element("releasedate")!.Value);
            Assert.Equal("3", partial.Element("players")!.Value);
            Assert.Equal("Puzzle,Music", partial.Element("genre")!.Value);
            var skipped = await local.Apply(first, new JsonObject { ["gamePlayers"] = 9 }, [new("videos", ".webm", Video)]);
            Assert.Empty(skipped.Written);
            Assert.Equal(["metadata", "videos"], skipped.Skipped);

            await Task.WhenAll(
                local.Apply(first, new JsonObject
                {
                    ["gameName"] = "New <Title> & Co.",
                    ["gameDeveloper"] = "Protected",
                    ["gamePublisher"] = "Protected"
                }, [], "metadata"),
                local.Apply(next, new JsonObject { ["gameName"] = "Next title" }, [new("covers", ".png", Png)]),
                local.Apply(solo, new JsonObject { ["gameName"] = "No source configured" }, [new("covers", ".png", Png)]));
            await local.Apply(next, null, [new("covers", ".jpg", [0xff, 0xd8, 0xff, 0xd9])], "covers");
            Assert.False(File.Exists(Path.Join(site.Data, "downloaded_media/famicom/covers/Next.png")));

            using var db = site.CreateConnection();
            db.Open();
            using var barrier = db.BeginTransaction(deferred: false);
            var prior = local.Library.RescanAsync();
            var started = local.Library.Status()["lastScanStartedAt"]!.GetValue<string>();
            var refresh = local.Library.RefreshEsdeOverlayAsync(CancellationToken.None);
            await Task.Delay(20);
            barrier.Rollback();
            await Task.WhenAll(prior, refresh).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotEqual(started, local.Library.Status()["lastScanStartedAt"]!.GetValue<string>());

            var stale = await Assert.ThrowsAsync<Service.ApiError>(() => local.Apply(first,
                new JsonObject { ["gameName"] = "Stale" }, [], "metadata"));
            Assert.Equal(409, stale.Status);
            Assert.Equal("Correction", local.Row(Stem + ".nes").GameDeveloper);
            Assert.Equal(2, XElement.Load(xml).Elements("game").Count());
            Assert.DoesNotContain("Protected", File.ReadAllText(xml));
            Assert.Equal(Video, File.ReadAllBytes(Path.Join(site.Data, $"downloaded_media/famicom/videos/{Stem}.webm")));
            Assert.False(File.Exists(Path.Join(site.Data, $"downloaded_media/famicom/covers/{Stem}.png")));
            Assert.Empty(Directory.EnumerateFiles(site.Data, "*.pending", SearchOption.AllDirectories));
        }
        await site.StartIndexedAsync();
        using var http = site.Client();
        var titles = await http.Get("roms");
        var rom = titles.Rom(Stem + ".nes");
        Assert.Equal("New <Title> & Co.", rom.Text("gameName"));
        Assert.Equal("Correction", rom.Text("gameDeveloper"));
        Assert.Equal("SQLite description", rom.Text("gameDescription"));
        rom.GetProperty("gamePublisher").Is(null);
        Assert.Equal(3, rom.GetProperty("gamePlayers").GetInt32());
        Assert.Equal(released, rom.Timestamp("gameReleaseDate"));
        var second = titles.Rom("Next.nes");
        Assert.Equal("Next title", second.Text("gameName"));
        await http.Bytes(FileUrl(Media(second, "covers")), [0xff, 0xd8, 0xff, 0xd9], "image/jpeg");
        var independent = titles.Rom("Solo.nes");
        Assert.Equal("No source configured", independent.Text("gameName"));
        await http.Bytes(FileUrl(Media(independent, "covers")), Png);
        Assert.Equal(original, File.ReadAllBytes(source));
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task NewerEditWhileMediaIsStagedPreventsBothRenames()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/Waiting.nes", [1]);
        await using var local = new OverlayHost(site);
        await local.StartAsync();
        var row = local.Row("Waiting.nes");
        using var db = site.CreateConnection();
        db.Open();
        using var transaction = db.BeginTransaction(deferred: false);
        var pending = Task.Run(() => local.Apply(row, new JsonObject { ["gameName"] = "Stale" },
            [new("covers", ".png", Png)]));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (Directory.EnumerateFiles(site.Data, "*.pending", SearchOption.AllDirectories).Count() != 2)
            await Task.Delay(5, timeout.Token);
        db.Execute("UPDATE roms SET game_name='Correction', updated_at=updated_at+1 WHERE id=@Id", new { row.Id }, transaction);
        transaction.Commit();
        var stale = await Assert.ThrowsAsync<Service.ApiError>(() => pending);
        Assert.Equal(409, stale.Status);
        Assert.Equal("Correction", local.Row(row.FileName).GameName);
        Assert.Empty(Directory.EnumerateFiles(Path.Join(site.Data, "gamelists"), "*", SearchOption.AllDirectories));
        Assert.Empty(Directory.EnumerateFiles(Path.Join(site.Data, "downloaded_media"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task RejectsUnsafeAmbiguousHiddenInvalidAndStaleTargetsWithoutPublishingPartialFiles()
    {
        await using var site = new TestSite(mounted: true);
        var romPath = site.Source("roms/nes/Active.nes", [1]);
        site.Source("roms/nes/Hidden.nes", [2]);
        site.Source("roms/nes/Duplicate.nes", [3]);
        site.Source("roms/nes/Duplicate.zip", [4]);
        var source = site.Source("gamelists/nes/gamelist.xml", "<gameList/>"u8.ToArray());
        var before = site.SourceSnapshot();
        await using var local = new OverlayHost(site);
        await local.StartAsync();
        var active = local.Row("Active.nes");
        var hidden = local.Row("Hidden.nes");
        site.Sql("UPDATE roms SET status = 0 WHERE file_name='Hidden.nes'");
        var metadata = new JsonObject { ["gameName"] = "Candidate" };
        Service.EsdeAsset[] cover = [new("covers", ".png", Png)];
        async Task Rejected(int status, Task<Service.EsdeWriteResult> result) =>
            Assert.Equal(status, (await Assert.ThrowsAsync<Service.ApiError>(() => result)).Status);

        await Rejected(404, local.Apply(hidden, metadata, []));
        await Rejected(503, local.Apply(local.Row("Duplicate.nes"), null, cover));
        await Rejected(400, local.Apply(active, metadata, [new("covers", ".png", "not an image"u8.ToArray())]));
        await Rejected(400, local.Apply(active, metadata, [new("videos", ".png", Png)]));
        await Rejected(400, local.Apply(active, metadata, [new("../covers", ".png", Png)]));
        var oversized = new byte[16 * 1024 * 1024 + 1];
        Png.CopyTo(oversized, 0);
        await Rejected(400, local.Apply(active, metadata, [new("covers", ".png", oversized)]));
        local.Library.Options.SharedRomMetadataEnabled = false;
        await Rejected(403, local.Apply(active, metadata, cover));
        local.Library.Options.SharedRomMetadataEnabled = true;
        local.Library.Options.StorageDirectory = Path.Join(site.Data, "gamelists", "uploads");
        await Rejected(503, local.Apply(active, metadata, []));
        local.Library.Options.StorageDirectory = site.Storage;

        var gamelists = Directory.CreateDirectory(Path.Join(site.Data, "gamelists/nes"));
        var xml = Path.Join(gamelists.FullName, "gamelist.xml");
        File.CreateSymbolicLink(xml, source);
        await Rejected(503, local.Apply(active, metadata, cover, "metadata"));
        File.Delete(xml);
        File.WriteAllText(xml, "<!DOCTYPE gameList><gameList/>");
        await Rejected(503, local.Apply(active, metadata, cover));
        Assert.Equal("<!DOCTYPE gameList><gameList/>", File.ReadAllText(xml));
        File.Delete(xml);
        var media = Path.Join(site.Data, "downloaded_media");
        Directory.CreateSymbolicLink(media, site.Settings["ESDE_MEDIA_DIRECTORY"]);
        await Rejected(503, local.Apply(active, metadata, cover));
        Assert.Empty(gamelists.EnumerateFiles());
        Directory.Delete(media);
        var old = Data(site, "downloaded_media/nes/covers/Active.png", Png);
        Data(site, "downloaded_media/nes/covers/Active.jpg", [0xff, 0xd8, 0xff]);
        await Rejected(503, local.Apply(active, metadata, cover, "covers"));
        Assert.Empty(gamelists.EnumerateFiles());
        Assert.Equal(Png, File.ReadAllBytes(old));
        Assert.Equal(before, site.SourceSnapshot());

        File.WriteAllBytes(romPath, [4, 5]);
        await Rejected(409, local.Apply(active, metadata, []));
        File.Delete(romPath);
        await Rejected(503, local.Apply(active, metadata, []));
        Assert.Empty(gamelists.EnumerateFiles());
    }

    [Fact]
    public async Task GroupedDiscsAreNotTargetsAndDesktopUsesTheActualInferredPlaylistFolder()
    {
        await using var site = new TestSite(mounted: true);
        const string folder = "Nested/Relay.m3u";
        const string member = folder + "/Relay (Disk 1 of 2).adf";
        var disk = site.Source("roms/amiga1200/" + member, [1]);
        site.Source($"roms/amiga1200/{folder}/Relay (Disk 2 of 2).adf", [2]);
        var original = site.SourceSnapshot();
        await using var local = new OverlayHost(site);
        await local.StartAsync();
        var metadata = new JsonObject { ["gameName"] = "Relay" };
        var grouped = await Assert.ThrowsAsync<Service.ApiError>(() => local.Apply(local.Row(member), metadata, []));
        Assert.Equal(404, grouped.Status);
        var parent = local.Row(folder + "/Relay.m3u");
        await local.Apply(parent, metadata, [new("covers", ".png", Png)]);
        await local.Library.RefreshEsdeOverlayAsync(CancellationToken.None);
        var changes = await local.Library.EsdeChangesAsync("amiga1200", CancellationToken.None);
        Assert.Equal(["downloaded_media/amiga1200/covers/Nested/Relay.png", "gamelists/amiga1200/gamelist.xml"],
            changes.Select(file => file.Path));
        using var list = changes[1].Open();
        var game = Assert.Single(XElement.Load(list).Elements("game"));
        Assert.Equal("./Nested/Relay.m3u", game.Element("path")!.Value);
        Assert.Equal(original, site.SourceSnapshot());
        var fresh = local.Row(parent.FileName);
        File.WriteAllBytes(disk, [1, 2]);
        var stale = await Assert.ThrowsAsync<Service.ApiError>(() => local.Apply(fresh, metadata, [], "metadata"));
        Assert.Equal(409, stale.Status);
    }
}
