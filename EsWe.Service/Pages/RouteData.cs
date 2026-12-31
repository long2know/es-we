using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.Features;

namespace EsWe.Service;

internal static partial class Api
{
    internal static void MapRouteData(WebApplication app)
    {
        string[] methods = [HttpMethods.Get, HttpMethods.Head];
        void Map(string path, string name)
        {
            IResult Handle(HttpContext c) => RouteData(c, "routes/" + name);
            app.MapMethods(path + ".data", methods, Handle);
            app.MapMethods(path + "/_.data", methods, Handle);
        }

        Map("/library", "library-home");
        Map("/library/collections", "library-collections");
        Map("/library/collections/{collectionId}", "library-collections");
        Map("/library/favorites", "library-favorites");
        Map("/library/history", "library-history");
        Map("/library/roms", "library-roms");
        Map("/library/platform/{platform}", "library-platform");
        Map("/library/platform/{platform}/rom/{fileName}", "library-platform-rom");
        Map("/demo", "demo");
        Map("/demo/platform/{platform}", "demo-platform");
        Map("/demo/platform/{platform}/rom/{fileName}", "demo-platform-rom");
        Map("/login", "login");
        Map("", "home");
        app.MapMethods("/_root.data", methods, (HttpContext c) => RouteData(c, "routes/home"));
        foreach (var language in PageTitles.Locales)
            Map("/" + language.ToLowerInvariant(), "home");
    }

    private static IResult RouteData(HttpContext c, string id)
    {
        c.Response.Headers.CacheControl = "private, no-store";
        c.Response.Headers.Append("Vary", "Accept");
        var json = c.Request.GetTypedHeaders().Accept.Any(item => item.Quality is not <= 0 &&
            item.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase));
        var loader = new PageLoader(c, RouteTarget(c), legacy: !json);
        if (json)
        {
            var data = loader.Load();
            if (!HttpMethods.IsHead(c.Request.Method))
                return Results.Json(data);
            c.Response.ContentType = "application/json; charset=utf-8";
            return Results.Empty;
        }
        return loader.SingleFetch(id);
    }

    private static string RouteTarget(HttpContext c)
    {
        // Kestrel's decoded Path cannot distinguish literal "%2F" from a slash inside a ROM name.
        var raw = c.Features.Get<IHttpRequestFeature>()?.RawTarget;
        var prefix = c.Request.PathBase.ToUriComponent();
        var path = raw != null && raw.StartsWith(prefix + "/", StringComparison.Ordinal)
            ? raw[prefix.Length..].Split('?', 2)[0] : c.Request.Path.ToUriComponent();
        path = path.TrimEnd('/');
        if (path is "/_root.data" or "/.data")
            path = "/";
        else if (path.EndsWith("/_.data", StringComparison.Ordinal))
            path = path[..^6];
        else if (path.EndsWith(".data", StringComparison.Ordinal))
            path = path[..^5];
        else
            throw new ApiError(404, "Page not found");
        return path + c.Request.QueryString;
    }

    private sealed partial class PageLoader
    {
        internal IResult SingleFetch(string id)
        {
            var filter = query.GetValueOrDefault("_routes");
            var selected = string.IsNullOrEmpty(filter) ? null : filter.Split(',');
            var root = selected is null || selected.Contains("root");
            var result = new RouteStream();
            JsonObject? page = null;
            if (selected is null || selected.Contains(id))
            {
                try
                {
                    page = ReadPage();
                }
                catch (ApiError error)
                {
                    result.Error(id, error.Status);
                }
                if (page?["redirect"] is { } redirect)
                {
                    var location = redirect.GetValue<string>();
                    // React Router restores its basename when applying a single-fetch redirect.
                    if (options.BaseUrl != "/" && location.StartsWith(options.BaseUrl + "/", StringComparison.Ordinal))
                        location = location[options.BaseUrl.Length..];
                    result.Redirect(location);
                    return result;
                }
            }

            JsonObject? common = null;
            if (root || (page is not null && id != "routes/login"))
            {
                common = WithCommon(new JsonObject());
                if (root)
                    result.Data("root", common);
            }
            if (page is not null)
            {
                if (id == "routes/login")
                    result.Data(id, page);
                else
                {
                    var fields = page.ToDictionary();
                    foreach (var (key, value) in common!)
                        if (key is not ("headElements" or "isHome"))
                            fields.TryAdd(key, value);
                    result.Data(id, fields);
                }
            }
            return result;
        }
    }
}
