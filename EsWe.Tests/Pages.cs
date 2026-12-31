namespace EsWe.Tests;

public sealed class Pages
{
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
