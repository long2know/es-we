using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Service = EsWe.Service;

namespace EsWe.Tests;

public sealed class Pages
{
    private sealed class StartupGate(CancellationToken started) : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => started;
        public CancellationToken ApplicationStopping => default;
        public CancellationToken ApplicationStopped => default;
        public void StopApplication() => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("/api/v1/page")]
    [InlineData("/library/roms.data")]
    public async Task JsonPageKeepsRunningStatusWhenScanFinishesDuringPageLoad(string path)
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/New.nes", Cartridge());
        var options = new Service.EsWeOptions
        {
            DataDirectory = site.Data,
            DatabasePath = site.Database,
            StorageDirectory = site.Storage,
            EnableSharedRomLibrary = true,
            SharedRomDirectory = site.Settings["SHARED_ROM_DIRECTORY"],
            SharedRomMetadataEnabled = false,
            SharedRomScanInterval = 0
        };
        var db = new Service.LibraryDb(options);
        using var started = new CancellationTokenSource();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = site.Data });
        builder.Services.AddSingleton(options);
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton(sp =>
            ActivatorUtilities.CreateInstance<Service.MountedLibrary>(sp, db, new StartupGate(started.Token)));
        builder.Services.AddSingleton(sp =>
        {
            // Finish the queued scan exactly when the page opens its first preference connection.
            var mounted = sp.GetRequiredService<Service.MountedLibrary>();
            started.Cancel();
            Assert.True(SpinWait.SpinUntil(() => !mounted.Status()["running"]!.GetValue<bool>(), TimeSpan.FromSeconds(5)));
            return db;
        });
        await using var app = builder.Build();
        Service.Api.MapPages(app.MapGroup("/api/v1"));
        Service.Api.MapRouteData(app);
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(item => item.RoutePattern.RawText == path);
        var context = new DefaultHttpContext { RequestServices = app.Services };
        context.Items[typeof(Service.UserInfo)] = new Service.UserInfo("owner", "Player", 0);
        context.Request.Method = "GET";
        context.Request.Path = path;
        context.Request.QueryString = new QueryString("?path=/library/roms");
        context.Request.Headers.Accept = "application/json";
        using var body = new MemoryStream();
        context.Response.Body = body;
        var library = app.Services.GetRequiredService<Service.MountedLibrary>();
        await library.StartAsync(CancellationToken.None);
        try
        {
            await endpoint.RequestDelegate!(context);
            var page = JsonElement.Parse(body.ToArray());
            Assert.Equal("New.nes", page.GetProperty("roms").Single().Text("fileName"));
            Assert.True(page.GetProperty("mountedLibrary").GetProperty("running").GetBoolean());
        }
        finally
        {
            await library.StopAsync(CancellationToken.None);
            using var connection = db.Open();
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(connection);
        }
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("HEAD", "")]
    [InlineData("GET", ".data")]
    [InlineData("HEAD", ".data")]
    public async Task ForeignCollectionDocumentsAndDataReturnPrivateNotFound(string method, string suffix)
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var owner = site.Client();
        using var other = site.Client("other");
        const string name = "Private weekend shortlist";
        const string file = "PrivateMember.nes";
        var rom = await owner.UploadRom(file);
        var collection = await owner.Api("POST", "collections", new { name }, 201);
        var id = collection.Text("id");
        (await owner.Api("PUT", $"collections/{id}/roms/{rom.Text("id")}")).Is(null);
        var path = $"library/collections/{id}{suffix}";
        using var denied = await other.Request(method, path, status: 404);
        denied.Private();
        Assert.Null(denied.Headers.Location);
        var body = await denied.Content.ReadAsStringAsync();
        if (method == "HEAD") Assert.Empty(body);
        Assert.DoesNotContain(name, body);
        Assert.DoesNotContain(file, body);
        Assert.DoesNotContain(rom.Text("id"), body);

        using var allowed = await owner.Request(method, path);
        allowed.Private();
        Assert.Equal(suffix == "" ? "text/html" : "text/x-script", allowed.Content.Headers.ContentType?.MediaType);
        if (method == "GET" && suffix == ".data")
        {
            var data = await allowed.Content.ReadAsStringAsync();
            Assert.Contains(name, data);
            Assert.Contains(file, data);
        }
    }

    [Fact]
    public async Task GameDataUnderNestedBaseRevalidatesTheSameEscapedUrlAfterCoreChanges()
    {
        await using var site = new TestSite(mounted: true) { Prefix = "/games/retro" };
        site.Source("roms/nes/Nested/Game.nes", Cartridge());
        await site.StartIndexedAsync();
        using var http = site.Client();
        var id = (await http.Get("roms")).Rom("Nested/Game.nes").Text("id");
        var state = await http.Api("POST", "states", State(id));
        const string path = "library/platform/nes/rom/Nested%2FGame.nes";
        var dataUrl = $"{path}.data?rom_id={id}";
        var coreUrl = $"preference/roms/{id}/core";

        async Task<JsonElement> Load(string? selected)
        {
            var expected = await http.Page($"/{path}?rom_id={id}");
            using var result = await http.Request("GET", dataUrl, null, 200, ("Accept", "application/json"));
            result.Private();
            Assert.Equal("application/json", result.Content.Headers.ContentType?.MediaType);
            var data = JsonElement.Parse(await result.Content.ReadAsByteArrayAsync());
            data.Is(expected);
            Assert.Equal(id, data.GetProperty("rom").Text("id"));
            Assert.Equal(selected ?? "fceumm", data.Text("core"));
            data.GetProperty("gameCorePreference").Is(new { @override = selected, platformCore = "fceumm" });
            return data;
        }

        (await Load(null)).GetProperty("state").Is(state);
        (await http.Api("PUT", coreUrl, new { core = "nestopia" })).Is(new { core = "nestopia" });
        (await Load("nestopia")).GetProperty("state").Is(null);
        using var legacy = await http.Request("GET", dataUrl);
        legacy.Private();
        Assert.Equal("text/x-script", legacy.Content.Headers.ContentType?.MediaType);
        var stream = await legacy.Content.ReadAsStringAsync();
        Assert.Contains(id, stream);
        Assert.Contains("gameCorePreference", stream);
        (await http.Api("PUT", coreUrl, new { core = (string?)null })).Is(new { core = (string?)null });
        (await Load(null)).GetProperty("state").Is(state);
        using var missing = await http.Request("GET", $"{path}.data?rom_id=missing", null, 404, ("Accept", "application/json"));
        missing.Private();
        Assert.DoesNotContain(id, await missing.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/games/retro")]
    public async Task DeploymentPrefixAppliesToDocumentRoutesAuthReturnsPwaAndJson(string prefix)
    {
        await using var site = new TestSite { Prefix = prefix };
        await site.StartAsync();
        using var guest = site.Client(null);
        using var signedIn = site.Client();
        if (prefix != "")
        {
            Assert.Equal(0, await site.HealthProbeAsync(prefix));
            Assert.NotEqual(0, await site.HealthProbeAsync("/wrong/base"));
            await guest.Redirect($"{prefix}?probe=1", $"{prefix}/?probe=1", 308);
            foreach (var path in new[] { "/login", "/api/v1/roms", "/health", $"{prefix}2/demo" })
            {
                using var outside = await guest.Request("GET", path, status: 404);
                Assert.Null(outside.Headers.Location);
            }
        }
        using var health = await guest.Request("GET", "health");
        JsonElement.Parse(await health.Content.ReadAsByteArrayAsync()).Is(new { status = "ok" });
        using var robots = await guest.Request("GET", "robots.txt");
        Assert.Equal("text/plain", robots.Content.Headers.ContentType?.MediaType);
        Assert.Equal("User-agent: *\nDisallow: /", await robots.Content.ReadAsStringAsync());
        using var manifest = await guest.Request("GET", "manifest.webmanifest");
        Assert.Equal("application/manifest+json", manifest.Content.Headers.ContentType?.MediaType);
        var pwa = JsonElement.Parse(await manifest.Content.ReadAsByteArrayAsync());
        Assert.Equal($"{prefix}/?pwa_version=1", pwa.Text("id"));
        Assert.Equal($"{prefix}/", pwa.Text("scope"));
        Assert.Equal($"{prefix}/library", pwa.Text("start_url"));
        Assert.Equal("standalone", pwa.Text("display"));
        var icons = pwa.GetProperty("icons");
        Assert.Equal(3, icons.GetArrayLength());
        Assert.All(icons.EnumerateArray(), icon => Assert.StartsWith($"{prefix}/assets/logo/", icon.Text("src")));
        Assert.Equal("maskable", icons[2].Text("purpose"));
        foreach (var path in new[] { "health", "robots.txt", "manifest.webmanifest" })
        {
            using var head = await guest.Request("HEAD", path);
            Assert.Empty(await head.Content.ReadAsByteArrayAsync());
        }

        await guest.Redirect("", $"{prefix}/library");
        await guest.Redirect("library", $"{prefix}/login");
        var target = $"{prefix}/library/roms?sort=added&direction=desc";
        await guest.Redirect("library/roms?sort=added&direction=desc",
            $"{prefix}/login?redirect_to={Uri.EscapeDataString(target)}");
        await signedIn.Redirect("login?redirect_to=" + Uri.EscapeDataString(target), target);
        foreach (var invalid in new[] { "https://outside.invalid/", "//outside.invalid", prefix + "//outside.invalid" })
            await signedIn.Redirect("login?redirect_to=" + Uri.EscapeDataString(invalid), $"{prefix}/library");
        await guest.Redirect("login/oidc", $"{prefix}/login");
        await guest.Redirect("login/oidc/callback", $"{prefix}/login");
        await guest.Redirect("login/google", prefix == "" ? "/" : prefix);
        (await guest.Page("/library")).Is(new { redirect = $"{prefix}/login" });
        (await signedIn.Page("/login?redirect_to=" + Uri.EscapeDataString(target))).Is(new { redirect = target });
        var login = await guest.Page("/login");
        Assert.Equal("login", login.Text("formType"));
        Assert.Equal($"{prefix}/library", login.Text("redirectTo"));
        var loginBase = prefix == "" ? "/" : prefix;
        Assert.Equal(loginBase, login.Text("basePath"));
        Assert.Equal("local", login.Text("authMode"));
        Assert.Equal("1", login.GetProperty("env").Text("RETROASSEMBLY_RUN_TIME_MAX_AUTO_STATES_PER_ROM"));
        Assert.DoesNotContain("DATA_DIRECTORY", login.GetRawText());
        Assert.DoesNotContain("STORAGE_DIRECTORY", login.GetRawText());
        await guest.Error("GET", "page?path=https%3A%2F%2Foutside.invalid", 400, "Expected a local page path");
        await signedIn.Error("GET", "unknown", 404, "Not Found");

        foreach (var path in new[] { "index.html", "login", "demo", "demo/platform/nes", "demo/platform/nes/rom/blaster.nes" })
            await Document(guest, path, loginBase);
        var demo = await guest.Page("/demo");
        Assert.NotEmpty(demo.Text("title"));
        var platform = await guest.Page("/demo/platform/nes");
        Assert.Equal("nes", platform.Text("platform"));
        Assert.EndsWith(" (Demo)", platform.Text("title"));
        Assert.Equal("blaster.nes (Demo)", (await guest.Page("/demo/platform/nes/rom/blaster.nes")).Text("title"));
        await guest.Page("/demo/platform/amiga1200", 404);
    }

    [Fact]
    public async Task HomeLanguageAndLibraryLoadersRetainFilteringPaginationAndPrivateGameDetail()
    {
        await using var site = new TestSite { Prefix = "/arcade" };
        site.Settings["SKIP_HOME"] = "false";
        site.Settings["ALLOW_CRAWLER"] = "true";
        await site.StartAsync();
        using var guest = site.Client(null);
        using var owner = site.Client();
        using var other = site.Client("other");
        using var robots = await guest.Request("GET", "robots.txt");
        Assert.Equal("User-agent: *\nAllow: /", await robots.Content.ReadAsStringAsync());
        await Document(guest, "", site.Prefix);
        Assert.True((await guest.Page("/")).GetProperty("isHome").GetBoolean());
        guest.DefaultRequestHeaders.AcceptLanguage.ParseAdd("de, en;q=0.5");
        await guest.Redirect("", "/arcade/de");
        await Document(guest, "de", site.Prefix);
        Assert.Equal("de", (await guest.Page("/de")).Text("language"));
        await guest.Page("/en", 404);
        await guest.Page("/not-a-locale", 404);
        await owner.Redirect("", "/arcade/library");

        var first = await owner.UploadRom("Alpha [1].nes");
        var id = first.Text("id");
        await owner.UploadRom("Beta.nes", [2]);
        (await owner.Api("POST", "favorites", new { romId = id })).GetProperty("romId").Is(id);
        var collection = await owner.Api("POST", "collections", new { name = "Trip" }, 201);
        var game = $"library/platform/nes/rom/Alpha%20%5B1%5D.nes?rom_id={id}";
        foreach (var path in new[] { "library", "library/collections", $"library/collections/{collection.Text("id")}",
                     "library/favorites", "library/history", "library/roms", "library/platform/nes", game })
        {
            using var redirect = await guest.Request("GET", path, status: 302);
            Assert.StartsWith("/arcade/login", redirect.Headers.Location!.OriginalString);
            await Document(owner, path, site.Prefix);
        }
        owner.DefaultRequestHeaders.Add("sec-ch-ua-mobile", "?1");
        var home = await owner.Page("/library");
        Assert.False(home.GetProperty("isLikelyDesktop").GetBoolean());
        home.GetProperty("currentUser").Is(new { id = "owner", username = "Player", libraryMode = 0 });
        Assert.Equal(id, home.GetProperty("favoriteRoms").Single().Text("id"));
        Assert.Equal(2, home.GetProperty("newAddedRoms").GetArrayLength());
        var grid = await owner.Page("/library/roms?sort=name&direction=desc");
        Assert.Equal(1, grid.GetProperty("platformCount").GetInt32());
        Assert.Equal(["Beta.nes", "Alpha [1].nes"], grid.GetProperty("roms").EnumerateArray().Select(x => x.Text("fileName")));
        var platform = await owner.Page("/library/platform/nes?filter=%20%5B1%5D%20&favorite=1");
        Assert.Equal("[1]", platform.Text("gameFilter"));
        Assert.True(platform.GetProperty("favorite").GetBoolean());
        Assert.Equal(id, platform.GetProperty("roms").Single().Text("id"));
        var detail = await owner.Page("/" + game);
        detail.GetProperty("rom").Is(await owner.Get($"roms/{id}"));
        Assert.Equal("fceumm", detail.Text("core"));
        await other.Page("/" + game, 404);
        await owner.Page($"/library/platform/nes/rom/Beta.nes?rom_id={id}", 404);
        await owner.Page("/library/platform/unknown", 404);
        await owner.Page("/library/platform/amiga600", 404);
    }

    [Fact]
    public async Task TitleFilterAndOrderPrecedePagingWithoutChangingFileOrderOrPrivateFavorites()
    {
        await using var site = new TestSite();
        site.Sql("""
            WITH RECURSIVE series(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM series WHERE i < 100)
            INSERT INTO roms (id, file_id, user_id, platform, file_name, game_name, created_at, updated_at, game_release_date)
            SELECT 'id-'||i, 'file-'||i, 'owner', 'nes', printf('Shelf-%03d.nes', 100-i),
                   printf('Alpha Signal %03d', i), i, i, CASE WHEN i=50 THEN 500 END FROM series;
            """);
        await site.StartAsync();
        using var owner = site.Client();
        using var reader = site.Client("shared");
        using var other = site.Client("other");
        const string path = "/library/platform/nes";
        await owner.UploadRom("Alpha Noise.nes");
        await owner.UploadRom("Beta Signal.nes", [2]);
        await other.UploadRom("Alpha Signal Private.nes", [3]);
        await owner.Api("POST", "favorites", new { romId = "id-100" });

        const string filter = "?filter=signal&initial=a";
        foreach (var (sort, expected) in new[]
                 { ("", "id-100"), ("&sort=name", "id-100"), ("&sort=added", "id-0"), ("&sort=released&direction=desc", "id-50") })
        {
            var page = await owner.Page(path + filter + sort);
            Assert.Equal(expected, page.GetProperty("roms")[0].Text("id"));
        }
        const string ordered = filter + "&sort=title";
        var first = await owner.Page(path + ordered);
        first.GetProperty("pagination").Is(new { current = 1, size = 100, total = 101, pages = 2 });
        Assert.Equal("A", first.Text("gameInitial"));
        Assert.Equal("title", first.Text("gameSort"));
        Assert.Equal("id-0", first.GetProperty("roms")[0].Text("id"));
        Assert.Equal("id-99", first.GetProperty("roms")[99].Text("id"));
        var second = await owner.Page(path + ordered + "&page=2");
        Assert.Equal("id-100", second.GetProperty("roms").Single().Text("id"));
        var descending = await owner.Page(path + ordered + "&direction=desc");
        Assert.Equal("id-100", descending.GetProperty("roms")[0].Text("id"));
        var favorites = await owner.Page(path + ordered + "&favorite=1");
        Assert.Equal("id-100", favorites.GetProperty("roms").Single().Text("id"));
        Assert.Empty((await reader.Page(path + ordered + "&favorite=1")).GetProperty("roms").EnumerateArray());
    }

    [Fact]
    public async Task InitialUsesMountedDisplayNamesCleanedLeavesAndArcadeFallback()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/A.nes", [1]);
        site.Source("roms/nes/Z.nes", [2]);
        site.Source("roms/nes/Shelf/[Demo] Birch (US).nes", [3]);
        site.Source("roms/nes/Shelf/42.nes", [4]);
        site.Source("gamelists/nes/gamelist.xml", """
            <gameList>
              <game><path>./A.nes</path><name>Zulu</name></game>
              <game><path>./Z.nes</path><name>Ámber</name></game>
            </gameList>
            """u8.ToArray());
        await site.StartIndexedAsync();
        using var owner = site.Client();
        const string path = "/library/platform/nes?sort=title";
        var titles = await owner.Page(path);
        Assert.Equal(["Shelf/42.nes", "Z.nes", "Shelf/[Demo] Birch (US).nes", "A.nes"],
            titles.GetProperty("roms").EnumerateArray().Select(game => game.Text("fileName")));
        foreach (var (initial, file) in new[] { ("A", "Z.nes"), ("B", "Shelf/[Demo] Birch (US).nes"), ("%23", "Shelf/42.nes") })
        {
            var page = await owner.Page($"{path}&initial={initial}");
            Assert.Equal(file, page.GetProperty("roms").Single().Text("fileName"));
        }
        var id = titles.Rom("A.nes").Text("id");
        await owner.Api("PATCH", $"roms/{id}", Form(("gameName", "")));
        Assert.Empty((await owner.Page(path + "&initial=Z")).GetProperty("roms").EnumerateArray());
        site.Sql("""
            INSERT INTO roms (id, file_id, user_id, platform, file_name, raw_game_metadata, created_at, updated_at)
            VALUES ('set', 'set-file', 'owner', 'arcade', 'set.zip', '{"libretro":{"name":"Orbit (World)"}}', 1, 1)
            """);
        var arcade = await owner.Page("/library/platform/arcade?initial=O&sort=title");
        Assert.Equal("set", arcade.GetProperty("roms").Single().Text("id"));
    }

    private static async Task Document(HttpClient http, string path, string basePath)
    {
        using var response = await http.Request("GET", path);
        response.Private();
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains($"data-base-url=\"{basePath}\"", html);
        Assert.Contains($"<base href=\"{basePath.TrimEnd('/')}/\"", html);
        Assert.Contains("id=\"root\"", html);
        Assert.DoesNotContain("__BASE_", html);
        using var head = await http.Request("HEAD", path);
        Assert.Equal("text/html", head.Content.Headers.ContentType?.MediaType);
        Assert.Empty(await head.Content.ReadAsByteArrayAsync());
    }
}
