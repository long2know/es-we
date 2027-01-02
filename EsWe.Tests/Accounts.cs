using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace EsWe.Tests;

public sealed class Accounts
{
    [Fact]
    public async Task NewDatabaseHasTheSameTablesIndexesAndMigrationWatermarkAsLegacy()
    {
        await using var legacy = new TestSite();
        await using var fresh = new TestSite(legacy: false);
        await fresh.StartAsync();
        using var client = fresh.Client(null);
        Assert.Equal("register", (await client.Page("/login")).Text("formType"));
        Assert.Equal(legacy.Definitions(), fresh.Definitions());
        const string watermark = "SELECT max(created_at) FROM __drizzle_migrations";
        Assert.Equal(legacy.Sql(watermark), fresh.Sql(watermark));
    }

    [Fact]
    public async Task NewInstallUsesScopedCookiesAndRetainsOnlyTheChangingSession()
    {
        await using var site = new TestSite(legacy: false) { Prefix = "/games/retro" };
        await site.StartAsync();
        using var browser = site.Client(null);
        using var second = site.Client(null);
        Assert.Equal("register", (await browser.Page("/login")).Text("formType"));
        await browser.Invalid("POST", "auth/register", Form(("username", "not-created")), "password");
        await browser.Error("POST", "auth/register", 400, "Password is required",
            Form(("username", "not-created"), ("password", "")));

        using var registration = await browser.Request("POST", "api/v1/auth/register",
            Form(("username", "  Ada  "), ("password", "first-Γ")));
        Assert.Equal("application/json", registration.Content.Headers.ContentType?.MediaType);
        var data = await registration.Content.ReadFromJsonAsync<JsonElement>();
        data.Fields("user", "session");
        var user = data.GetProperty("user");
        var id = user.Text("id");
        Assert.NotEmpty(id);
        user.Is(new { id, username = "Ada", libraryMode = 0 });
        var session = data.GetProperty("session");
        session.Fields("id", "userId", "authenticationMethod", "createdAt", "updatedAt", "lastActivityAt",
            "expiresAt", "status", "token", "ip", "userAgent");
        Assert.Equal("password", session.Text("authenticationMethod"));
        Assert.Equal("EsWeContracts/1.0", session.Text("userAgent"));
        Assert.Equal(id, session.Text("userId"));
        Assert.Equal(1, session.GetProperty("status").GetInt32());
        var created = session.Timestamp("createdAt");
        Assert.InRange(session.Timestamp("lastActivityAt"), created - 5000, created + 5000);
        Assert.InRange(session.Timestamp("expiresAt") - created, 2_592_000_000L - 5000, 2_592_000_000L + 5000);
        var token = session.Text("token");
        Assert.NotEmpty(token);
        var cookie = Assert.Single(registration.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith($"token={token};", cookie);
        Assert.Contains("path=/games/retro;", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("HttpOnly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SameSite=Strict", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("expires=", cookie, StringComparison.OrdinalIgnoreCase);
        (await browser.Get("users/current")).Is(user);

        Assert.Equal("login", (await second.Page("/login")).Text("formType"));
        var login = await second.Api("POST", "auth/login", Form(("username", " Ada "), ("password", "first-Γ")));
        login.GetProperty("user").Is(user);
        Assert.NotEqual(token, login.GetProperty("session").Text("token"));
        using var proxied = site.Client(null);
        using var secure = await proxied.Request("POST", "api/v1/auth/login",
            Form(("username", "Ada"), ("password", "first-Γ")), 200, ("X-Forwarded-Proto", "https"));
        Assert.Contains("; secure", Assert.Single(secure.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);
        (await second.Get("users/current")).Is(user);
        await browser.Invalid("PATCH", "auth/password", Form(("password", "first-Γ"), ("newPassword", "unused")), "new_password");
        (await browser.Api("PATCH", "auth/password", Form(("password", "first-Γ"), ("new_password", "second-Γ")))).Is(true);
        (await browser.Get("users/current")).Is(user);
        await second.Error("GET", "roms", 400, "Unauthorized");
        await second.Error("POST", "auth/login", 401, "Invalid username or password",
            Form(("username", "Ada"), ("password", "first-Γ")));
        (await second.Api("POST", "auth/login", Form(("username", "Ada"), ("password", "second-Γ"))))
            .GetProperty("user").Is(user);

        using var logout = await browser.Request("GET", "logout", status: 302);
        Assert.Equal("/games/retro", logout.Headers.Location?.OriginalString);
        var removal = Assert.Single(logout.Headers.GetValues("Set-Cookie"));
        Assert.StartsWith("token=;", removal);
        Assert.Contains("path=/games/retro", removal, StringComparison.OrdinalIgnoreCase);
        browser.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        await browser.Error("GET", "roms", 400, "Unauthorized");
        (await second.Get("users/current")).Is(user);
        Assert.Equal(1L, site.Sql("SELECT count(*) FROM sessions WHERE status=1"));
    }

    [Fact]
    public async Task OpensMigratedDataRenewsLegacySessionsAndPreservesStorageAcrossRestart()
    {
        await using var site = new TestSite();
        var schema = site.Schema();
        site.Sql("""
            INSERT INTO roms (id,user_id,file_name,file_id,platform,game_name,game_release_date,raw_game_metadata,created_at,updated_at)
              VALUES ('imported','owner','Import.nes','roms/nes/import.nes','nes','Original',946684800000,
                      '{"libretro":{"name":"Imported title","id":"legacy"}}',1000,2000);
            INSERT INTO favorites (id,user_id,rom_id,created_at,updated_at) VALUES ('fav','owner','imported',1000,1000);
            INSERT INTO launch_records (id,user_id,rom_id,core,platform,created_at,updated_at)
              VALUES ('run','owner','imported','fceumm','nes',3000,3000);
            INSERT INTO user_preferences (id,user_id,ui,created_at,updated_at) VALUES ('ui','owner','{"language":"de"}',1,1);
            INSERT INTO sessions (id,user_id,token,last_activity_at,expires_at,created_at,updated_at,authentication_method,status)
              VALUES ('expired','owner','fixture-expired',1,1,1,1,'password',1),
                     ('disabled','owner','fixture-disabled',1,4102444800000,1,1,'password',0),
                     ('sso','owner','fixture-sso',1,4102444800000,1,1,'oidc',1);
            """);
        Directory.CreateDirectory(Path.Combine(site.Storage, "roms/nes"));
        File.WriteAllBytes(Path.Combine(site.Storage, "roms/nes/import.nes"), Cartridge());
        await site.StartAsync();
        using var legacy = site.Client();
        var user = new { id = "owner", username = "Player", libraryMode = 0 };
        (await legacy.Get("users/current")).Is(user);
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Assert.InRange((long)site.Sql("SELECT expires_at FROM sessions WHERE id='session-owner'")!,
            now + 29L * 86400000, now + 31L * 86400000);
        Assert.InRange((long)site.Sql("SELECT last_activity_at FROM sessions WHERE id='session-owner'")!, now - 60_000, now);
        foreach (var name in new[] { "expired", "disabled", "sso" })
        {
            using var invalid = site.Client(name);
            await invalid.Error("GET", "roms", 400, "Unauthorized");
        }
        using var login = site.Client(null);
        var result = await login.Api("POST", "auth/login", Form(("username", "Player"), ("password", "fixture-Γ")));
        result.GetProperty("user").Is(user);
        var rom = await login.Get("roms/imported");
        Assert.Equal("2000-01-01T00:00:00.000Z", rom.Text("gameReleaseDate"));
        Assert.Equal(1000L, rom.Timestamp("createdAt"));
        Assert.Equal(1, rom.GetProperty("isFavorite").GetInt32());
        rom.GetProperty("rawGameMetadata").Is(new { libretro = new { name = "Imported title", id = "legacy" } });
        Assert.Equal("de", (await login.Get("preference")).GetProperty("ui").Text("language"));
        Assert.Equal(3000L, (await login.Get("launch_records")).Rom("Import.nes").Timestamp("lastLaunched"));
        await login.Bytes("roms/imported/content", Cartridge());
        await login.Api("PATCH", "roms/imported", Form(("gameName", "Edited")));
        var state = await login.Api("POST", "states", State("imported"));
        await site.StopAsync();
        Assert.Equal(schema, site.Schema());
        await site.StartAsync();
        using var restarted = site.Client();
        (await restarted.Get("users/current")).Is(user);
        Assert.Equal("Edited", (await restarted.Get("roms/imported")).Text("gameName"));
        (await restarted.Get("roms/imported/states")).Single().Is(state);
        await restarted.Bytes(FileUrl(state.Text("fileId")), [0, 7, 255, 2]);
        Assert.Equal("ok", site.Sql("PRAGMA integrity_check"));
        Assert.Equal(schema, site.Schema());
    }

    [Fact]
    public async Task OnlyOldestActiveManagedUserCanListCreateChangeAndRevokeProfiles()
    {
        await using var site = new TestSite();
        site.Sql("""
            INSERT INTO users (id,username,status,created_at,updated_at)
              VALUES ('old','Deactivated',0,0,0),('remote','Remote',1,0,0);
            INSERT INTO oidc_identities(id,user_id,issuer,subject,created_at,updated_at)
              VALUES ('binding','remote','urn:retroassembly:authentik:forward-auth','remote-id',0,0);
            """);
        await site.StartAsync();
        using var owner = site.Client();
        using var guest = site.Client(null);
        var userList = await owner.Get("users");
        Assert.Equal(["owner", "shared", "other"], userList.EnumerateArray().Select(x => x.Text("id")));
        foreach (var account in userList.EnumerateArray())
        {
            account.Fields("id", "username", "libraryMode", "createdAt", "lastActivityAt", "isSuper");
            Assert.Equal(account.Text("id") == "owner", account.GetProperty("isSuper").GetBoolean());
        }
        await owner.Error("PATCH", "users/owner", 400, "Cannot modify super user", Form(("libraryMode", "1")));
        await owner.Error("DELETE", "users/owner", 400, "Cannot delete yourself");
        await owner.Error("DELETE", "users/remote", 404, "User not found");
        await owner.Error("PATCH", "users/old", 404, "User not found", Form(("libraryMode", "1")));
        await owner.Error("POST", "users", 400, "Password is required", Form(("username", "Reader Two")));
        var created = await owner.Api("POST", "users", Form(("username", " Reader Two "), ("password", "demo-123")));
        var id = created.Text("id");
        created.Is(new { id, username = "Reader Two", libraryMode = 0 });
        var users = await owner.Get("users");
        users[3].GetProperty("lastActivityAt").Is(null);
        await owner.Invalid("PATCH", $"users/{id}", Form(("libraryMode", "invalid")), "libraryMode");
        var updated = await owner.Api("PATCH", $"users/{id}", Form(("libraryMode", "1")));
        updated.Is(new { id, username = "Reader Two", libraryMode = 1 });
        var loggedIn = await guest.Api("POST", "auth/login", Form(("username", "Reader Two"), ("password", "demo-123")));
        loggedIn.GetProperty("user").Is(updated);
        (await guest.Get("users/current")).Is(updated);
        await guest.Error("GET", "users", 403, "Forbidden");
        Assert.True((await owner.Get("users"))[3].Timestamp("lastActivityAt") > 0);
        (await owner.Api("DELETE", $"users/{id}")).Is(new { success = true });
        await owner.Error("DELETE", $"users/{id}", 404, "User not found");
        await guest.Error("GET", "roms", 400, "Unauthorized");
        Assert.Equal(0L, site.Sql("SELECT status FROM users WHERE id=$id", ("$id", id)));
        Assert.Equal(0L, site.Sql("SELECT status FROM sessions WHERE user_id=$id", ("$id", id)));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("true", "too-short")]
    public async Task AuthentikRejectsInvalidProxySecretsUnlessExplicitlyDisabled(string? required, string secret)
    {
        await using var site = new TestSite();
        site.EsWeSettings["AuthMode"] = "authentik";
        site.EsWeSettings["AuthentikProxySecret"] = secret;
        if (required != null) site.EsWeSettings["AuthentikRequireProxySecret"] = required;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(site.StartAsync);
        Assert.Contains("AUTHENTIK_PROXY_SECRET must contain at least 32 printable ASCII characters", error.Message);
    }

    [Theory]
    [InlineData("authentik", "")]
    [InlineData("external", "stale")]
    public async Task OptionalProxySecretStillRequiresAuthentikIdentityGroupAndAdminUid(string mode, string secret)
    {
        await using var site = new TestSite(mounted: true);
        site.EsWeSettings["AuthMode"] = mode;
        site.EsWeSettings["AuthentikRequireProxySecret"] = "false";
        site.EsWeSettings["AuthentikProxySecret"] = secret;
        site.EsWeSettings["AuthentikRequiredGroup"] = "Players";
        site.EsWeSettings["AuthentikAdminUid"] = "admin";
        await site.StartAsync();
        using var http = site.Client();
        await http.Error("GET", "users/current", 401, "Authentication required", null, ("X-Authentik-Username", "Player"));
        http.DefaultRequestHeaders.Add("X-Authentik-Uid", "member");
        await http.Error("GET", "users/current", 401, "Authentication required");
        http.DefaultRequestHeaders.Add("X-Authentik-Username", "Player");
        await http.Error("GET", "users/current", 403, "Forbidden", null, ("X-Authentik-Groups", "NotPlayers"));
        Assert.Equal(0L, site.Sql("SELECT count(*) FROM oidc_identities"));

        http.DefaultRequestHeaders.Add("X-Authentik-Groups", "Staff|Players");
        var member = await http.Get("users/current");
        Assert.Equal("Player", member.Text("username"));
        Assert.NotEqual("owner", member.Text("id"));
        await http.Error("GET", "mounted-library/hidden", 403, "Forbidden");
        http.DefaultRequestHeaders.Add("X-RetroAssembly-Proxy-Secret", "ignored");
        (await http.Api("GET", "mounted-library/hidden", null, 200, ("X-Authentik-Uid", "admin"))).Is(Array.Empty<object>());
    }

    [Fact]
    public async Task DisablingTheAuthentikSecretKeepsSplitLocalProxyAuthenticationIndependent()
    {
        var local = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var site = new TestSite();
        site.EsWeSettings["AuthMode"] = "split";
        site.EsWeSettings["AuthentikRequireProxySecret"] = "false";
        site.EsWeSettings["AuthentikProxySecret"] = local;
        site.EsWeSettings["LocalProxySecret"] = local;
        await site.StartAsync();
        using var http = site.Client();
        http.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        await http.Error("GET", "users/current", 401, "Authentication required");
        await http.Error("GET", "users/current", 401, "Authentication required", null, ("X-RetroAssembly-Proxy-Secret", "wrong"));
        var owner = await http.Api("GET", "users/current", null, 200, ("X-RetroAssembly-Proxy-Secret", local));
        Assert.Equal("owner", owner.Text("id"));
        var remote = await http.Api("GET", "users/current", null, 200,
            ("X-Authentik-Uid", "remote"), ("X-Authentik-Username", "Player"));
        Assert.NotEqual("owner", remote.Text("id"));
    }

    [Theory]
    [InlineData("authentik")]
    [InlineData("external")]
    [InlineData("split")]
    public async Task ProxyAccountsUseTheImmutableUidAndDoNotOwnLocalSessions(string mode)
    {
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var site = new TestSite(mounted: true) { Prefix = "/arcade" };
        site.Settings["AUTH_MODE"] = mode;
        site.Settings["AUTHENTIK_PROXY_SECRET"] = secret;
        site.Settings["AUTHENTIK_REQUIRED_GROUP"] = "Players";
        site.Settings["AUTHENTIK_ADMIN_UID"] = "remote-1";
        await site.StartAsync();
        using var http = site.Client();
        if (mode == "split")
        {
            Assert.Equal("owner", (await http.Get("users/current")).Text("id"));
            http.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");
        }
        using var missing = await http.Request("GET", "api/v1/users/current", status: 401);
        missing.Private();
        http.DefaultRequestHeaders.Add("X-Authentik-Uid", "remote-1");
        http.DefaultRequestHeaders.Add("X-Authentik-Username", "Player");
        await http.Error("GET", "users/current", 401, "Authentication required", null, ("X-Authentik-Groups", "Players"));
        await http.Error("GET", "users/current", 401, "Authentication required", null,
            ("X-Authentik-Groups", "Players"), ("X-RetroAssembly-Proxy-Secret", "wrong"));
        http.DefaultRequestHeaders.Add("X-RetroAssembly-Proxy-Secret", secret);
        using var wrongGroup = await http.Request("GET", "api/v1/users/current", null, 403,
            ("X-Authentik-Groups", "NotPlayers|Staff"));
        wrongGroup.Private();
        Assert.Equal(0L, site.Sql("SELECT count(*) FROM oidc_identities"));
        http.DefaultRequestHeaders.Add("X-Authentik-Groups", "Staff|Players|Readers");
        using var current = await http.Request("GET", "api/v1/users/current");
        current.Private();
        Assert.False(current.Headers.Contains("Set-Cookie"));
        var identity = await current.Content.ReadFromJsonAsync<JsonElement>();
        var id = identity.Text("id");
        identity.Is(new { id, username = "Player", libraryMode = 0 });
        Assert.NotEqual("owner", id);
        Assert.NotEqual("remote-1", id);
        Assert.Equal(id, site.Sql("SELECT user_id FROM oidc_identities WHERE subject='remote-1'"));
        http.DefaultRequestHeaders.Remove("X-Authentik-Username");
        http.DefaultRequestHeaders.Add("X-Authentik-Username", "Renamed");
        (await http.Get("users/current")).Is(new { id, username = "Renamed", libraryMode = 0 });
        (await http.Get("mounted-library/hidden")).Is(Array.Empty<object>());
        foreach (var (method, path) in new[] { ("POST", "auth/login"), ("POST", "auth/register"), ("PATCH", "auth/password"),
                     ("GET", "users"), ("POST", "users"), ("PATCH", "users/owner"), ("DELETE", "users/owner") })
            await http.Error(method, path, 403, "Accounts are managed by the identity provider");
        await http.Redirect("logout", "/outpost.goauthentik.io/sign_out");
        Assert.Equal(0L, site.Sql("SELECT count(*) FROM sessions WHERE user_id=$id", ("$id", id)));
        Assert.Equal(1L, site.Sql("SELECT status FROM sessions WHERE user_id='owner'"));
    }
}
