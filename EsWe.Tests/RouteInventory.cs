namespace EsWe.Tests;

public sealed class InventorySite : IAsyncLifetime
{
    internal TestSite Site { get; } = new();
    public Task InitializeAsync() => Site.StartAsync();
    public Task DisposeAsync() => Site.DisposeAsync().AsTask();
}

// All 55 method/path pairs from d00c8483 src/api/routes, plus XML, page, scraper
// and ES-DE export routes. These cases exercise the negative path. Domain tests exercise
// real successful calls, so a catch-all auth error cannot stand in for a route.
public sealed class RouteInventory(InventorySite fixture) : IClassFixture<InventorySite>
{
    [Theory]
    [InlineData("POST", "auth/login", 401)]
    [InlineData("POST", "auth/register", 409)]
    [InlineData("PATCH", "auth/password", 401)]
    [InlineData("GET", "users/current", 200)]
    [InlineData("GET", "users", 403)]
    [InlineData("POST", "users", 403)]
    [InlineData("PATCH", "users/:id", 403)]
    [InlineData("DELETE", "users/:id", 403)]
    [InlineData("GET", "collections/for-rom/:romId", 401)]
    [InlineData("POST", "collections", 401)]
    [InlineData("PATCH", "collections/:collectionId", 401)]
    [InlineData("DELETE", "collections/:collectionId", 401)]
    [InlineData("PUT", "collections/:collectionId/roms/:romId", 401)]
    [InlineData("DELETE", "collections/:collectionId/roms/:romId", 401)]
    [InlineData("POST", "favorites", 400)]
    [InlineData("DELETE", "favorites/:romId", 400)]
    [InlineData("GET", "files/:id{.+}", 400)]
    [InlineData("GET", "launch_records", 400)]
    [InlineData("POST", "launch_records", 400)]
    [InlineData("GET", "mounted-library", 400)]
    [InlineData("PATCH", "mounted-library", 400)]
    [InlineData("POST", "mounted-library", 400)]
    [InlineData("POST", "mounted-library/cancel", 400)]
    [InlineData("GET", "mounted-library/hidden", 400)]
    [InlineData("POST", "mounted-library/hidden/:id/restore", 400)]
    [InlineData("POST", "mounted-library/metadata", 400)]
    [InlineData("POST", "mounted-library/artwork", 400)]
    [InlineData("GET", "mounted-library/scraper/settings", 400)]
    [InlineData("PATCH", "mounted-library/scraper/settings", 400)]
    [InlineData("POST", "mounted-library/scraper/search", 400)]
    [InlineData("GET", "mounted-library/scraper/preview/:id", 400)]
    [InlineData("POST", "mounted-library/scraper/apply", 400)]
    [InlineData("POST", "mounted-library/scraper/jobs", 400)]
    [InlineData("GET", "mounted-library/scraper/jobs/:id/events", 400)]
    [InlineData("GET", "mounted-library/esde/diff", 400)]
    [InlineData("GET", "mounted-library/esde/export.zip", 400)]
    [InlineData("GET", "preference", 400)]
    [InlineData("POST", "preference", 400)]
    [InlineData("PUT", "preference/roms/:id/core", 400)]
    [InlineData("POST", "preference/bioses", 400)]
    [InlineData("DELETE", "preference/bioses", 400)]
    [InlineData("GET", "roms", 400)]
    [InlineData("POST", "roms", 400)]
    [InlineData("DELETE", "roms", 400)]
    [InlineData("GET", "roms/search", 400)]
    [InlineData("GET", "roms/:id", 400)]
    [InlineData("PATCH", "roms/:id", 400)]
    [InlineData("DELETE", "roms/:id", 400)]
    [InlineData("POST", "roms/:id/boxart", 400)]
    [InlineData("DELETE", "roms/:id/boxart", 400)]
    [InlineData("POST", "roms/:id/thumbnail", 400)]
    [InlineData("DELETE", "roms/:id/thumbnail/:thumbnailId{.+}", 400)]
    [InlineData("GET", "roms/:id/content", 400)]
    [InlineData("GET", "roms/:id/discs/:disc", 400)]
    [InlineData("GET", "roms/:id/match", 400)]
    [InlineData("POST", "roms/:id/match", 400)]
    [InlineData("POST", "roms/:id/retry-artwork", 400)]
    [InlineData("POST", "roms/:id/identify", 400)]
    [InlineData("GET", "roms/:id/states", 400)]
    [InlineData("DELETE", "roms/:id/launch_records", 400)]
    [InlineData("GET", "roms/:id/in-game-save", 400)]
    [InlineData("PUT", "roms/:id/in-game-save", 400)]
    [InlineData("GET", "states", 400)]
    [InlineData("POST", "states", 400)]
    [InlineData("DELETE", "states/:id", 400)]
    [InlineData("GET", "mounted-library/gamelists/:system/gamelist.xml", 400)]
    [InlineData("GET", "page", 404)]
    public async Task RejectsInvalidOrForbiddenRequestBeforeMutation(string method, string route, int status)
    {
        var path = route.Replace(":id{.+}", "roms/nes/unlisted.nes").Replace(":id", "owner")
            .Replace(":romId", "absent").Replace(":collectionId", "absent").Replace(":disc", "1")
            .Replace(":thumbnailId{.+}", "attachments/owner/nes/absent/x.png").Replace(":system", "nes");
        var account = route switch
        {
            "auth/password" or "page" => "owner",
            "users" or "users/:id" => "other",
            _ => null
        };
        using var http = fixture.Site.Client(account);
        if (route == "users/current")
        {
            using var current = await http.Request(method, "api/v1/" + path, status: status);
            Assert.Equal("application/json", current.Content.Headers.ContentType?.MediaType);
            Assert.Empty(await current.Content.ReadAsByteArrayAsync());
            return;
        }
        if (route == "page")
        {
            var result = await http.Page("/library/collections/nonexistent", status);
            Assert.Equal("Collection not found", result.Text("message"));
            return;
        }
        var message = route switch
        {
            "auth/register" => "Username already exists",
            "auth/login" => "Invalid username or password",
            "auth/password" => "Invalid current password",
            "users" or "users/:id" => "Forbidden",
            _ when route.StartsWith("collections", StringComparison.Ordinal) => "Authentication required",
            _ => "Unauthorized"
        };
        var form = (route.StartsWith("auth/", StringComparison.Ordinal) || route.StartsWith("users", StringComparison.Ordinal))
            && (method == "PATCH" || method == "POST")
            ? Form(("username", "Player"), ("password", "not-the-password"), ("new_password", "unused"), ("libraryMode", "1"))
            : null;
        await http.Error(method, path, status, message, form);
    }
}
