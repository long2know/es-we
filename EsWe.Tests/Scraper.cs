using System.Collections.Concurrent;
using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace EsWe.Tests;

public sealed class Scraper
{
    private const string Root = "mounted-library/scraper/";
    private const string ApiRoot = "api/v1/" + Root;
    private const string Screen = "screenscraper";
    private const string Games = "thegamesdb";
    private const string DevPassword = "synthetic+developer&pass";
    private const string Key = "fixture+private&key";
    private const string ScreenHost = "https://api.screenscraper.fr/api2/";

    [Fact]
    public async Task OfflineSettingsPersistOnlyPrivateOverridesAndNeverDiscloseCredentials()
    {
        await using var site = new TestSite(mounted: true) { Prefix = "/arcade/test" };
        site.Source("roms/Famicom/Group/Probe.nes", Cartridge());
        foreach (var key in new[] { "ScraperProvider", "ScraperRegion", "ScraperLanguage", "ScreenScraperDevId",
            "ScreenScraperDevPassword", "ScreenScraperUser", "ScreenScraperPassword", "TheGamesDbApiKey" })
            site.EsWeSettings[key] = "";
        await site.StartIndexedAsync();
        using var owner = site.Client();
        using var other = site.Client("other");
        var systems = new[] { new { system = "Famicom", platform = "nes" } };
        using (var response = await owner.Request("GET", ApiRoot + "settings"))
        {
            response.Private();
            JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync()).Is(new
            {
                provider = Screen,
                language = "en",
                region = "us",
                networkAllowed = false,
                configured = new { screenscraper = false, thegamesdb = false },
                systems
            });
        }
        foreach (var (method, path) in new[] { ("GET", "settings"), ("PATCH", "settings"), ("POST", "jobs"),
            ("GET", "jobs/unknown/events"), ("POST", "search"), ("POST", "apply"), ("GET", "preview/unknown") })
            await other.Error(method, Root + path, 403, "Forbidden");
        foreach (var (method, path) in new[] { ("POST", "jobs"), ("POST", "search"), ("POST", "apply"), ("GET", "preview/unknown") })
            Assert.Equal("metadata-policy", (await owner.Api(method, Root + path, status: 403)).Text("code"));
        await owner.Invalid("PATCH", Root + "settings", new { provider = "unexpected" });
        await owner.Invalid("PATCH", Root + "settings", new { region = "../" });
        await owner.Invalid("PATCH", Root + "settings", new { endpoint = ScreenHost });
        await owner.Api("PATCH", Root + "settings", new { screenScraperPassword = "  ", theGamesDbApiKey = "" });
        Assert.Empty(Directory.EnumerateFiles(site.Data, "scraper-settings*"));
        var configured = new
        {
            provider = Games,
            language = "fr",
            region = "eu",
            networkAllowed = false,
            configured = new { screenscraper = true, thegamesdb = false },
            systems
        };
        var changes = new
        {
            provider = Games,
            language = "FR",
            region = "eu",
            screenScraperDevId = "fixture-developer",
            screenScraperDevPassword = DevPassword,
            screenScraperUser = "fixture-member",
            screenScraperPassword = "fixture-user-pass"
        };
        var file = Path.Combine(site.Data, "scraper-settings.json");
        if (OperatingSystem.IsLinux())
        {
            const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (File.Open(file, new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew, UnixCreateMode = mode })) { }
            var actual = File.GetUnixFileMode(file);
            File.Delete(file);
            if (actual != mode)
            {
                var error = await owner.Api("PATCH", Root + "settings", changes, 503);
                Assert.Equal("scraper-permissions", error.Text("code"));
                Assert.Empty(Directory.EnumerateFiles(site.Data, "scraper-settings*"));
                return;
            }
        }
        (await owner.Api("PATCH", Root + "settings", changes)).Is(configured);
        (await owner.Api("PATCH", Root + "settings", new { screenScraperDevPassword = "  " })).Is(configured);
        if (OperatingSystem.IsLinux())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.DoesNotContain("fixture-member", (await owner.Page("/library")).GetRawText());
        await site.StopAsync();
        await site.StartIndexedAsync();
        using (var restarted = site.Client())
            (await restarted.Get(Root + "settings")).Is(configured);
        await site.StopAsync();
        site.EsWeSettings["TheGamesDbApiKey"] = Key;
        site.EsWeSettings["ScraperProvider"] = Screen;
        await site.StartIndexedAsync();
        using var seeded = site.Client();
        var next = await seeded.Api("PATCH", Root + "settings", new { language = "de" });
        next.GetProperty("configured").Is(new { screenscraper = true, thegamesdb = true });
        Assert.Equal(Games, next.Text("provider"));
        Assert.DoesNotContain("theGamesDbApiKey", await File.ReadAllTextAsync(file));
        File.Delete(file);
        var protectedFile = site.Source("roms/Famicom/untouched", "untouched"u8.ToArray());
        File.CreateSymbolicLink(file, protectedFile);
        await seeded.Api("PATCH", Root + "settings", new { theGamesDbApiKey = Key }, 503);
        Assert.Equal("untouched", await File.ReadAllTextAsync(protectedFile));
    }

    [Fact]
    public async Task ExtendedCatalogRequestsUseSpecificSystemIdsAndStopBeforeUnsupportedLookups()
    {
        using var certificate = ProviderNetwork.LocalCertificate();
        await using var provider = new LoopbackProvider(certificate);
        var ids = new ConcurrentQueue<string>();
        provider.App.MapGet("/api2/jeuRecherche.php", (HttpRequest request) =>
        {
            ids.Enqueue(request.Query["systemeid"].ToString());
            return Results.NotFound();
        });
        provider.App.MapGet("/v1.1/Games/ByGameName", (HttpRequest request) =>
        {
            ids.Enqueue(request.Query["filter[platform]"].ToString());
            return Results.NotFound();
        });
        await provider.App.StartAsync();
        await using var site = Online(provider, certificate.RawData);
        (string File, string ScreenId, string? GamesId)[] systems =
        [
            ("3do/Disc.iso", "29", "25"), ("arduboy/Game.hex", "263", null), ("atarijaguar/Game.jag", "27", "28"),
            ("c64/Tape.tap", "66", "40"), ("vic20/Disk.d64", "73", "4945"), ("neogeocdjp/Disc.chd", "70", "4956"),
            ("nds/Game.nds", "15", "8"), ("MegaCD/Disc.chd", "20", "21"), ("saturn/Disc.chd", "22", "17"),
            ("SuperGrafx/Card.sgx", "105", null), ("TG-CD/Disc.chd", "114", "4955"),
            ("vectrex/Game.bin", "102", "4939"), ("uzebox/Game.uze", "216", null)
        ];
        foreach (var system in systems) site.Source("roms/" + system.File, [1]);
        await site.StartIndexedAsync();
        using var http = site.Client();
        foreach (var (file, screen, games) in systems)
        {
            var romId = (string)site.Sql("SELECT id FROM roms WHERE json_extract(mounted_source,'$.path')=$file", ("$file", file))!;
            var lookup = new { romId, provider = Screen, query = "Signal" };
            await http.Api("POST", Root + "search", lookup);
            var result = await http.Api("POST", Root + "search", lookup with { provider = Games }, games == null ? 422 : 200);
            if (games == null) Assert.Equal("scraper-unsupported", result.Text("code"));
            Assert.Equal(games == null ? [screen] : new[] { screen, games }, ids.ToArray());
            ids.Clear();
        }
    }

    [Fact]
    public async Task ScreenLookupUsesVerifiedZipPayloadAndAppliesOnlySelectedUnprotectedAssets()
    {
        using var certificate = ProviderNetwork.LocalCertificate();
        await using var provider = new LoopbackProvider(certificate);
        var queries = new ConcurrentQueue<IQueryCollection>();
        var downloads = new ConcurrentQueue<string>();
        var video = "....ftypisomSynthetic container"u8.ToArray();
        provider.App.MapGet("/api2/jeuInfos.php", (HttpRequest request) =>
        {
            queries.Enqueue(request.Query);
            return Results.Json(new
            {
                response = new
                {
                    jeu = new
                    {
                        id = "42",
                        systeme = new { id = "3" },
                        roms = new[] { new { romcrc = "65dd7338", romsize = "16400" } },
                        noms = new[] { new { region = "us", text = "US name" }, new { region = "eu", text = "Europe name" } },
                        dates = new[] { new { region = "eu", text = "1991-05-03" } },
                        synopsis = new[] { new { langue = "en", text = "English" }, new { langue = "fr", text = "Français" } },
                        editeur = new { text = "Foundry" },
                        developpeur = new { text = "Harbor" },
                        joueurs = new { text = "1-4" },
                        genres = new[] { new { noms = new[] { new { langue = "fr", text = "Arcade" } } } },
                        medias = new[]
                {
                    new { type = "box-2D", region = "us", url = ScreenHost + "mediaJeu.php?media=us" },
                    new { type = "box-2D", region = "eu", url = ScreenHost + "mediaJeu.php?media=eu&devpassword=fixture-private" },
                    new { type = "video-normalized", region = "wor", url = ScreenHost + "mediaVideoJeu.php?media=video" },
                    new { type = "manuel", region = "eu", url = ScreenHost + "mediaManuelJeu.php?media=manual" },
                    new { type = "ss", region = "us", url = "https://untrusted.invalid/injected.png" }
                }
                    }
                }
            });
        });
        provider.App.MapGet("/api2/{media}", (HttpRequest request) =>
        {
            var asset = request.Query["media"].ToString();
            downloads.Enqueue(asset);
            return asset == "video" ? Results.Bytes(video, "video/mp4") : Results.Bytes(Png, "image/png");
        });
        await provider.App.StartAsync();
        await using var site = Online(provider, certificate.RawData);
        site.EsWeSettings["ScraperRegion"] = "eu";
        site.EsWeSettings["ScraperLanguage"] = "fr";
        site.Source("roms/Famicom/Private/Untitled.zip", Zip("./Nested/Valid.nes"));
        site.Source("roms/Famicom/Other.nes", Cartridge());
        site.Source("gamelists/Famicom/gamelist.xml",
            "<gameList><game><path>./Private/Untitled.zip</path><name>Local</name></game></gameList>"u8.ToArray());
        site.Source("media/Famicom/covers/Private/Untitled.png", [.. Png, 5]);
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var http = site.Client();
        var roms = await http.Get("roms");
        var romId = roms.Rom("Private/Untitled.zip").Text("id");
        await http.Api("PATCH", "roms/" + romId, Form(("gameDeveloper", "Personal")));
        var search = await http.Api("POST", Root + "search", new { romId, provider = Screen });
        Assert.DoesNotContain("http", search.GetRawText());
        Assert.DoesNotContain("fixture-private", search.GetRawText());
        search.GetProperty("existing").Is(new[] { "metadata", "covers" });
        var query = Assert.Single(queries);
        Assert.Equal("3", query["systemeid"]);
        Assert.Equal("65DD7338", query["crc"]);
        Assert.Equal("Valid.nes", query["romnom"]);
        Assert.Equal("16400", query["romtaille"]);
        Assert.Equal(DevPassword, query["devpassword"]);
        Assert.Equal("member", query["ssid"]);
        Assert.Equal("sample+pass", query["sspassword"]);
        var candidate = search.GetProperty("candidates").Single();
        candidate.GetProperty("metadata").Is(new
        {
            gameName = "Europe name",
            gameDescription = "Français",
            gameDeveloper = "Harbor",
            gamePublisher = "Foundry",
            gameGenres = "Arcade",
            gamePlayers = 4,
            gameReleaseDate = DateTimeOffset.Parse("1991-05-03T00:00:00Z").ToUnixTimeMilliseconds()
        });
        var media = candidate.GetProperty("media").EnumerateArray().ToDictionary(item => item.Text("kind"));
        Assert.Equal(["covers", "manuals", "videos"], media.Keys.Order());
        media["manuals"].Fields("kind");
        Assert.Empty(downloads);
        var videoPath = ApiRoot + "preview/" + media["videos"].Text("previewId");
        using (var response = await http.Request("GET", videoPath, null, 206, ("Range", "bytes=4-11")))
        {
            response.Private();
            Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("ftypisom", await response.Content.ReadAsStringAsync());
        }
        using (await http.Request("GET", videoPath, null, 416, ("Range", "bytes=200-"))) { }
        await http.Bytes(Root + "preview/" + media["covers"].Text("previewId"), Png, "image/png");
        var snapshot = search.Text("snapshot");
        var candidateId = candidate.Text("candidateId");
        var assets = new[] { "metadata", "covers", "videos" };
        // Transfer admin authority in this isolated database: an admin check alone must not grant another user's match.
        site.Sql("UPDATE users SET created_at = 0 WHERE id = 'other'");
        using (var nextAdmin = site.Client("other"))
        {
            await nextAdmin.Get(Root + "settings");
            await nextAdmin.Api("GET", Root + "preview/" + media["covers"].Text("previewId"), status: 404);
            await nextAdmin.Api("POST", Root + "apply", new { romId, snapshot, candidateId, assets }, 404);
        }
        site.Sql("UPDATE users SET created_at = 3 WHERE id = 'other'");
        await http.Invalid("POST", Root + "apply", new { romId, snapshot, candidateId, assets, overwrite = new[] { "screenshots" } });
        await http.Api("POST", Root + "apply", new { romId = roms.Rom("Other.nes").Text("id"), snapshot, candidateId, assets }, 409);
        (await http.Api("POST", Root + "apply", new { romId, snapshot, candidateId, assets, overwrite = new[] { "covers" } }))
            .Is(new { written = assets, skipped = Array.Empty<string>() });
        Assert.Equal(["video", "eu"], downloads.ToArray());
        var updated = await http.Get("roms/" + romId);
        Assert.Equal("Local", updated.Text("gameName"));
        Assert.Equal("Personal", updated.Text("gameDeveloper"));
        Assert.Equal("Français", updated.Text("gameDescription"));
        Assert.Equal(video, await File.ReadAllBytesAsync(Path.Combine(site.Data, "downloaded_media/Famicom/videos/Private/Untitled.mp4")));
        Assert.Equal(Png, await File.ReadAllBytesAsync(Path.Combine(site.Data, "downloaded_media/Famicom/covers/Private/Untitled.png")));
        var xml = await File.ReadAllTextAsync(Path.Combine(site.Data, "gamelists/Famicom/gamelist.xml"));
        Assert.DoesNotContain("Harbor", xml);
        Assert.DoesNotContain("Europe name", xml);
        await http.Api("GET", Root + "preview/" + media["videos"].Text("previewId"), status: 409);
        await http.Api("POST", Root + "apply", new { romId, snapshot, candidateId, assets }, 409);
        Assert.Equal(before, site.SourceSnapshot());
        Assert.DoesNotContain("screenscraper.fr", site.Log);
        Assert.DoesNotContain("synthetic", site.Log);
    }

    [Fact]
    public async Task GamesDbMissingJobUsesActualFolderAndOnlyWritesAnUnambiguousTitleWithReplayableProgress()
    {
        using var certificate = ProviderNetwork.LocalCertificate();
        await using var provider = new LoopbackProvider(certificate);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookups = new ConcurrentQueue<IQueryCollection>();
        var media = new ConcurrentQueue<string>();
        provider.App.MapGet("/v1.1/Games/ByGameName", async (HttpRequest request) =>
        {
            lookups.Enqueue(request.Query);
            var title = request.Query["name"].ToString();
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var game = new
            {
                id = 51,
                game_title = title,
                platform = 7,
                overview = "A synthetic game",
                release_date = "1990-01-02",
                players = 2,
                developers = new[] { 13 },
                publishers = new[] { 14 },
                genres = new[] { 15 }
            };
            return Results.Json(new
            {
                code = 200,
                data = new { count = 2, games = new[] { game, game with { id = 52, platform = title == "Ambiguous" ? 7 : 6 } } },
                include = new
                {
                    boxart = new
                    {
                        base_url = new { original = "https://cdn.thegamesdb.net/images/original/" },
                        data = new Dictionary<string, object>
                        {
                            ["51"] = new[]
                            {
                                new { type = "boxart", side = "back", filename = "boxart/back/51.png" },
                                new { type = "boxart", side = "front", filename = "boxart/front/51.png" }
                            }
                        }
                    }
                }
            });
        });
        foreach (var (path, key, id, name) in new[] { ("Developers/ByDeveloperID", "developers", 13, "Creator"),
            ("Publishers/ByPublisherID", "publishers", 14, "Press"), ("Genres/ByGenreID", "genres", 15, "Puzzle") })
            provider.App.MapGet("/v1/" + path, (HttpRequest request) =>
                request.Query["id"] == id.ToString() && request.Query["apikey"] == Key
                ? Results.Json(new
                {
                    data = new Dictionary<string, object>
                    {
                        [key] = new Dictionary<string, object> { [id.ToString()] = new { id, name } }
                    }
                }) : Results.BadRequest());
        provider.App.MapGet("/images/original/boxart/front/51.png", (HttpRequest request) =>
        {
            media.Enqueue(request.Host + request.QueryString.Value);
            return Results.Bytes(Png, "image/png");
        });
        await provider.App.StartAsync();
        await using var site = Online(provider, certificate.RawData);
        foreach (var path in new[] { "Famicom/Group/Pulse (USA).nes", "Famicom/Ambiguous.nes", "Famicom/Complete.nes", "nes/Outside.nes" })
            site.Source("roms/" + path, Cartridge());
        site.Source("media/Famicom/covers/Complete.png", [.. Png, 7]);
        site.Source("gamelists/Famicom/gamelist.xml", """
            <gameList>
              <game><path>./Group/Pulse (USA).nes</path><name>Local title</name></game>
              <game><path>./Complete.nes</path><name>Already known</name><desc>Existing</desc><developer>Old</developer>
              <publisher>Old</publisher><genre>Trivia</genre><players>1</players><releasedate>19900102</releasedate></game>
            </gameList>
            """u8.ToArray());
        var before = site.SourceSnapshot();
        var status = await site.StartIndexedAsync();
        Assert.False(status.GetProperty("automaticMetadataEnabled").GetBoolean());
        using var http = site.Client();
        var assets = new[] { "metadata", "covers" };
        var job = new { provider = Games, system = "Famicom", missingOnly = true, assets, overwrite = assets };
        await http.Api("POST", Root + "jobs", job with { system = "famicom" }, 400);
        var jobId = (await http.Api("POST", Root + "jobs", job, 202)).Text("jobId");
        var streamPath = ApiRoot + $"jobs/{jobId}/events";
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("scraper-busy", (await http.Api("POST", Root + "jobs", job, 409)).Text("code"));
        using var stream = await http.GetAsync(streamPath, HttpCompletionOption.ResponseHeadersRead);
        stream.Private();
        Assert.Equal("text/event-stream", stream.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await stream.Content.ReadAsStreamAsync());
        var first = await reader.ReadLineAsync() ?? throw new EndOfStreamException();
        Assert.StartsWith("data: ", first);
        var progress = JsonSerializer.Deserialize<JsonElement>(first[6..]);
        Assert.Equal("running", progress.Text("state"));
        Assert.Equal(3, progress.GetProperty("total").GetInt32());
        release.TrySetResult();
        var remaining = await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
        var expected = new { state = "completed", total = 3, processed = 3, written = 1, skipped = 2, errors = 0 };
        LastEvent(remaining).Is(expected);
        using var replay = await http.Request("GET", streamPath);
        var late = await replay.Content.ReadAsStringAsync();
        LastEvent(late).Is(expected);
        Assert.Single(late.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.DoesNotContain("http", remaining);
        Assert.Equal(["Ambiguous", "Pulse"], lookups.Select(q => q["name"].ToString()).Order());
        Assert.All(lookups, query =>
        {
            Assert.Equal(Key, query["apikey"]);
            Assert.Equal("boxart", query["include"]);
            Assert.Equal("7", query["filter[platform]"]);
        });
        Assert.Equal("cdn.thegamesdb.net", Assert.Single(media));
        var xml = await File.ReadAllTextAsync(Path.Combine(site.Data, "gamelists/Famicom/gamelist.xml"));
        Assert.Contains("<path>./Group/Pulse (USA).nes</path>", xml);
        Assert.DoesNotContain("<name>", xml);
        Assert.DoesNotContain("Ambiguous", xml);
        Assert.DoesNotContain("Complete", xml);
        Assert.DoesNotContain("thegamesdb", xml);
        Assert.False(Directory.Exists(Path.Combine(site.Data, "gamelists/nes")));
        var game = (await http.Get("roms")).Rom("Group/Pulse (USA).nes");
        Assert.Equal("Local title", game.Text("gameName"));
        Assert.Equal("Creator", game.Text("gameDeveloper"));
        Assert.Equal("Press", game.Text("gamePublisher"));
        Assert.Equal("Puzzle", game.Text("gameGenres"));
        Assert.Equal("1990-01-02T00:00:00.000Z", game.Text("gameReleaseDate"));
        await http.Bytes(FileUrl(game.GetProperty("mountedSource").GetProperty("esde").GetProperty("media").Single().Text("fileId")), Png);
        Assert.Equal(before, site.SourceSnapshot());
        Assert.DoesNotContain("thegamesdb.net", site.Log);
    }

    [Fact]
    public async Task FilenameFallbackRejectsUnsafeMediaAndProtectsAnEditDuringDownload()
    {
        using var certificate = ProviderNetwork.LocalCertificate();
        await using var provider = new LoopbackProvider(certificate);
        var requests = new ConcurrentQueue<IQueryCollection>();
        var downloads = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.App.MapGet("/api2/jeuInfos.php", (HttpRequest request) =>
        {
            requests.Enqueue(request.Query);
            return Results.NotFound();
        });
        provider.App.MapGet("/api2/jeuRecherche.php", (HttpRequest request) =>
        {
            requests.Enqueue(request.Query);
            if (request.Query["recherche"] == "Limit") return Results.Text(DevPassword, statusCode: 429);
            var entry = new
            {
                id = 1,
                systeme = new { id = 9 },
                noms = new[] { new { region = "us", text = "Probe" } },
                synopsis = new[] { new { langue = "en", text = "upstream " + DevPassword } },
                editeur = new { text = ScreenHost + "bad" },
                medias = new[]
                {
                    new { type = "box-2D", url = ScreenHost + "mediaJeu.php?media=redirect" },
                    new { type = "box-3D", url = ScreenHost + "mediaJeu.php?media=bad" },
                    new { type = "mixrbv2", url = ScreenHost + "mediaJeu.php?media=large" },
                    new { type = "ss", url = ScreenHost + "mediaJeu.php?media=slow" },
                    new { type = "marquee", url = "https://api.screenscraper.fr:8443/api2/mediaJeu.php" },
                    new { type = "video", url = "https://api.screenscraper.fr@untrusted.invalid/api2/mediaVideoJeu.php" },
                    new { type = "manuel", url = "http://api.screenscraper.fr/api2/mediaManuelJeu.php" }
                }
            };
            return Results.Json(new { response = new { jeux = new[] { entry, entry with { id = 2, systeme = new { id = 3 } } } } });
        });
        provider.App.MapGet("/api2/mediaJeu.php", async (HttpRequest request) =>
        {
            var media = request.Query["media"].ToString();
            downloads.Enqueue(media);
            if (media == "redirect") return Results.Redirect(ScreenHost + "mediaJeu.php?media=never");
            if (media == "bad") return Results.Bytes("<html>"u8.ToArray(), "image/png");
            if (media == "large") return Results.Bytes([.. Png, .. new byte[16 * 1024 * 1024]], "image/png");
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return Results.Bytes(Png, "image/png");
        });
        await provider.App.StartAsync();
        await using var site = Online(provider, certificate.RawData);
        site.EsWeSettings["ScreenScraperUser"] = "";
        site.EsWeSettings["ScreenScraperPassword"] = "";
        site.EsWeSettings["TheGamesDbApiKey"] = "";
        site.Source("roms/Gameboy/Secret folder/Probe (USA).gb", "123456789"u8.ToArray());
        site.Source("roms/Gameboy/Ambiguous.zip", Zip("one.gb", "two.gb"));
        await site.StartIndexedAsync();
        using var http = site.Client();
        var list = await http.Get("roms");
        var romId = list.Rom("Secret folder/Probe (USA).gb").Text("id");
        var lookup = new { romId, provider = Screen };
        var unconfigured = await http.Api("POST", Root + "search", lookup with { provider = Games }, 409);
        Assert.Equal("scraper-unconfigured", unconfigured.Text("code"));
        await http.Api("POST", Root + "jobs", new { provider = Games, missingOnly = false, assets = new[] { "metadata" } }, 409);
        await http.Api("POST", Root + "search", lookup with { romId = list.Rom("Ambiguous.zip").Text("id") }, 422);
        Assert.Empty(requests);
        var search = await http.Api("POST", Root + "search", lookup);
        Assert.Equal(2, requests.Count);
        Assert.Equal("9", requests.First()["systemeid"]);
        Assert.Equal("CBF43926", requests.First()["crc"]);
        Assert.Equal("Probe (USA).gb", requests.First()["romnom"]);
        Assert.False(requests.First().ContainsKey("ssid"));
        Assert.Equal("Probe", requests.Last()["recherche"]);
        Assert.False(requests.Last().ContainsKey("crc"));
        var candidate = search.GetProperty("candidates").Single();
        candidate.GetProperty("metadata").Is(new { gameName = "Probe" });
        var media = candidate.GetProperty("media").EnumerateArray().ToDictionary(item => item.Text("kind"));
        Assert.Equal(["3dboxes", "covers", "miximages", "screenshots"], media.Keys.Order());
        foreach (var kind in new[] { "covers", "3dboxes", "miximages" })
        {
            var error = await http.Api("GET", Root + "preview/" + media[kind].Text("previewId"), status: 502);
            Assert.DoesNotContain("http", error.GetRawText());
        }
        Assert.Equal(["redirect", "bad", "large"], downloads.ToArray());
        var apply = http.Api("POST", Root + "apply", new
        {
            romId,
            snapshot = search.Text("snapshot"),
            candidateId = candidate.Text("candidateId"),
            assets = new[] { "metadata", "screenshots" },
            overwrite = new[] { "metadata" }
        }, 409);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await http.Api("PATCH", "roms/" + romId, Form(("gameName", "Concurrent edit")));
        release.TrySetResult();
        Assert.Equal("metadata-stale", (await apply).Text("code"));
        Assert.Equal("Concurrent edit", (await http.Get("roms/" + romId)).Text("gameName"));
        Assert.False(File.Exists(Path.Combine(site.Data, "gamelists/Gameboy/gamelist.xml")));
        Assert.False(File.Exists(Path.Combine(site.Data, "downloaded_media/Gameboy/screenshots/Secret folder/Probe (USA).png")));
        var limited = await http.Api("POST", Root + "search", new { provider = Screen, romId, query = "Limit" }, 429);
        Assert.Equal("scraper-quota", limited.Text("code"));
        Assert.Equal(3, requests.Count);
        Assert.DoesNotContain("synthetic", limited.GetRawText() + site.Log);
    }

    [Fact]
    public async Task AllSystemsJobRequiresReturnedCrcEvidenceAndRefreshesPartialSuccessOnQuotaFailure()
    {
        using var certificate = ProviderNetwork.LocalCertificate();
        await using var provider = new LoopbackProvider(certificate);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        provider.App.MapGet("/api2/jeuInfos.php", async (HttpRequest request) =>
        {
            var count = Interlocked.Increment(ref calls);
            if (count == 3)
            {
                blocked.TrySetResult();
                await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
                return Results.Text(DevPassword, statusCode: 430);
            }
            return Results.Json(new
            {
                response = new
                {
                    jeu = new
                    {
                        id = 90,
                        systeme = new { id = request.Query["systemeid"].ToString() },
                        nom = count == 1 ? "Verified" : "Unrelated guess",
                        rom = new { romcrc = count == 1 ? request.Query["crc"].ToString() : "DEADBEEF" }
                    }
                }
            });
        });
        provider.App.MapGet("/api2/jeuRecherche.php", (HttpRequest request) =>
            Results.Json(new
            {
                response = new
                {
                    jeux = new[]
            {
                new { id = 91, systeme = new { id = request.Query["systemeid"].ToString() }, nom = "Unrelated guess" }
            }
                }
            }));
        await provider.App.StartAsync();
        await using var site = Online(provider, certificate.RawData);
        site.Source("roms/nes/First.nes", Cartridge());
        site.Source("roms/Famicom/Second.nes", Cartridge());
        site.Source("roms/Gameboy/Third.gb", "123456789"u8.ToArray());
        var original = await site.StartIndexedAsync();
        using var http = site.Client();
        var job = await http.Api("POST", Root + "jobs",
            new { provider = Screen, missingOnly = false, assets = new[] { "metadata" } }, 202);
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(original.Text("lastScanStartedAt"), (await http.Get("mounted-library")).Text("lastScanStartedAt"));
        release.TrySetResult();
        var events = await http.GetStringAsync(ApiRoot + "jobs/" + job.Text("jobId") + "/events");
        LastEvent(events).Is(new { state = "failed", total = 3, processed = 3, written = 1, skipped = 1, errors = 1 });
        Assert.DoesNotContain("synthetic", events + site.Log);
        var roms = (await http.Get("roms")).GetProperty("roms");
        var named = Assert.Single(roms.EnumerateArray(), rom => rom.GetProperty("gameName").ValueKind == JsonValueKind.String);
        Assert.Equal("Verified", named.Text("gameName"));
    }

    private static JsonElement LastEvent(string events)
    {
        var final = events.Split('\n', StringSplitOptions.RemoveEmptyEntries).Last();
        Assert.StartsWith("data: ", final);
        return JsonSerializer.Deserialize<JsonElement>(final[6..]);
    }

    private static TestSite Online(LoopbackProvider provider, byte[] certificate)
    {
        var site = new TestSite(mounted: true) { ProviderCertificate = certificate };
        site.Settings["SHARED_ROM_METADATA_ENABLED"] = "true";
        site.Settings["MSLEUTH_HOST"] = provider.Origin + "/";
        site.EsWeSettings["ScreenScraperDevId"] = "sample-id";
        site.EsWeSettings["ScreenScraperDevPassword"] = DevPassword;
        site.EsWeSettings["ScreenScraperUser"] = "member";
        site.EsWeSettings["ScreenScraperPassword"] = "sample+pass";
        site.EsWeSettings["TheGamesDbApiKey"] = Key;
        return site;
    }

    private static byte[] Zip(params string[] names)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var name in names)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(Cartridge());
            }
        return memory.ToArray();
    }
}
