using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;

namespace EsWe.Service;

public partial class Program
{
    private const int DefaultHttpPort = 3000;
    private static readonly string[] ReadMethods = [HttpMethods.Get, HttpMethods.Head];

    public static async Task<int> Main(string[] args)
    {
        var probe = args.Contains("--health-probe");
        var webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = probe ? [.. args.Where(arg => arg != "--health-probe")] : args,
            WebRootPath = Directory.Exists(webRoot) ? webRoot : null
        });
        if (probe)
            return await ProbeAsync(builder.Configuration);
        if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]) &&
            string.IsNullOrWhiteSpace(builder.Configuration["HTTP_PORTS"]))
            builder.WebHost.UseUrls($"http://0.0.0.0:{DefaultHttpPort}");

        var options = EsWeOptions.Load(builder.Configuration, builder.Environment);
        if (options.EnableSharedRomLibrary)
        {
            MountedLibrary.ValidateConfiguration(options);
            EsdeIndex.ValidateRoots(options);
        }
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<LibraryDb>();
        builder.Services.AddHttpClient();
        builder.Services.AddHttpClient("mounted-metadata").ConfigurePrimaryHttpMessageHandler(() =>
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All });
        // Both scraper APIs authenticate with query parameters.
        builder.Services.AddHttpClient("scraper").RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() =>
            new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All });
        builder.Services.AddSingleton<MountedLibrary>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<MountedLibrary>());
        builder.Services.AddSingleton<Scraper>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<Scraper>());
        builder.Services.Configure<FormOptions>(form => form.MultipartBodyLengthLimit = long.MaxValue);
        Api.AddAuth(builder, options);

        var app = builder.Build();
        app.Services.GetRequiredService<LibraryDb>().Initialize();
        UseBasePath(app, options.BaseUrl);
        app.UseRouting();
        app.Use(HandleErrors);
        Api.UseAuth(app);
        app.Use(ResolveRequest);

        var api = app.MapGroup("/api/v1");
        Api.MapAuth(app, api);
        Api.MapRoms(api);
        Api.MapFiles(api);
        Api.MapMountedLibrary(api);
        Api.MapMetadata(api);
        Api.MapPreference(api);
        Api.MapActivity(api);
        Api.MapSaves(api);
        Api.MapPages(api);
        Api.MapRouteData(app);

        app.MapMethods("/health", ReadMethods, () => Results.Ok(new { status = "ok" }));
        app.MapMethods("/manifest.webmanifest", ReadMethods, Manifest);
        app.MapMethods("/robots.txt", ReadMethods, () =>
            Results.Text("User-agent: *\n" + (options.AllowCrawler ? "Allow: /" : "Disallow: /")));
        MapClient(app, options);
        await app.RunAsync();
        return 0;
    }

    private static async Task<int> ProbeAsync(IConfiguration configuration)
    {
        try
        {
            var mount = EsWeOptions.NormalizeBaseUrl(configuration["EsWe:BaseUrl"] ?? configuration["BASE_URL"]).TrimEnd('/');
            var port = DefaultHttpPort;
            if (configuration["urls"] is { Length: > 0 } urls)
            {
                var address = urls.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(BindingAddress.Parse)
                    .FirstOrDefault(endpoint => endpoint.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase));
                if (address == null)
                    return 1;
                port = address.Port;
            }
            else if (configuration["HTTP_PORTS"] is { Length: > 0 } ports && !int.TryParse(ports.Split(';')[0], out port))
                return 1;
            if (port is < 1 or > 65535)
                return 1;

            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            {
                Timeout = TimeSpan.FromSeconds(3),
                MaxResponseContentBufferSize = 4096
            };
            using var response = await http.GetAsync($"http://127.0.0.1:{port}{mount}/health");
            if (response.StatusCode != HttpStatusCode.OK)
                return 1;
            var health = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
            return health?.GetValueOrDefault("status") == "ok" ? 0 : 1;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException
                                     or InvalidOperationException or FormatException or ArgumentException)
        {
            return 1;
        }
    }

    private static void UseBasePath(WebApplication app, string baseUrl)
    {
        var prefix = baseUrl == "/" ? PathString.Empty : new PathString(baseUrl);
        app.Use(async (c, next) =>
        {
            if (!c.Request.Path.StartsWithSegments(prefix, StringComparison.Ordinal, out var path)
                || path.Value?.StartsWith("//", StringComparison.Ordinal) == true)
            {
                c.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (!path.HasValue && prefix.HasValue)
            {
                c.Response.Redirect($"{prefix}/{c.Request.QueryString}", permanent: true, preserveMethod: true);
                return;
            }
            await next(c);
        });
        if (prefix.HasValue)
            app.UsePathBase(prefix);
    }

    private static async Task HandleErrors(HttpContext c, RequestDelegate next)
    {
        try
        {
            await next(c);
        }
        catch (OperationCanceledException) when (c.RequestAborted.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (!c.Response.HasStarted)
        {
            var error = exception switch
            {
                ApiError failure => failure,
                BadHttpRequestException request => new ApiError(request.StatusCode, request.Message),
                JsonException => new ApiError(400, "Malformed JSON in request body"),
                InvalidDataException => new ApiError(400, "Malformed FormData request."),
                _ => new ApiError(500, "Unknown error")
            };
            if (error.Status == 500)
                c.RequestServices.GetRequiredService<ILogger<Program>>().LogError(exception, "Request failed");
            c.Response.Clear();
            c.Response.Headers.CacheControl = "private, no-store";
            object body = error.Code == null ? new { error.Message } : new { error.Code, error.Message };
            await Results.Json(body, statusCode: error.Status).ExecuteAsync(c);
        }
    }

    private static async Task ResolveRequest(HttpContext c, RequestDelegate next)
    {
        var path = c.Request.Path;
        if (path == "/health")
        {
            await next(c);
            return;
        }
        var options = Api.Options(c);
        if (options.AuthMode is "authentik" or "split" || path.StartsWithSegments("/api"))
            c.Response.Headers.CacheControl = "private, no-store";

        var user = await Api.ResolveUserAsync(c);
        c.Items[typeof(UserInfo)] = user;
        if (path.StartsWithSegments("/api"))
        {
            if (c.GetEndpoint() == null || !path.StartsWithSegments("/api/v1", out var route))
                throw new ApiError(404, "Not Found");
            if (!route.StartsWithSegments("/auth") && !route.StartsWithSegments("/users") &&
                !route.StartsWithSegments("/page"))
            {
                if (user == null)
                    throw route.StartsWithSegments("/collections")
                        ? new ApiError(401, "Authentication required")
                        : new ApiError(400, "Unauthorized");
                if (!options.EnableSharedRomLibrary && route.StartsWithSegments("/mounted-library"))
                    throw new ApiError(404, "Mounted library is not enabled");

                // Disc images and emulator states can exceed Kestrel's 30 MB body limit.
                if (c.Request.HasFormContentType && (route == "/roms" || route == "/states" || route == "/preference/bioses")
                    && c.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = null;
            }
        }
        else if (user == null && (path.StartsWithSegments("/library") || path == "/library.data"))
        {
            var login = $"{c.Request.PathBase}/login";
            // Re-encoding the decoded path collapses a literal %252F to a slash escape.
            var raw = c.Features.Get<IHttpRequestFeature>()?.RawTarget;
            var target = raw?.StartsWith($"{c.Request.PathBase}/library", StringComparison.Ordinal) == true
                ? raw : c.Request.GetEncodedPathAndQuery();
            c.Response.Redirect(target == $"{c.Request.PathBase}/library"
                ? login : QueryHelpers.AddQueryString(login, "redirect_to", target));
            return;
        }
        await next(c);
    }

    private static void MapClient(WebApplication app, EsWeOptions options)
    {
        var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
        string? shell = null;
        if (index.Exists)
        {
            using var reader = new StreamReader(index.CreateReadStream());
            shell = reader.ReadToEnd()
                .Replace("__BASE_URL__", options.BaseUrl)
                .Replace("__BASE_HREF__", options.BaseUrl == "/" ? "/" : options.BaseUrl + "/");
            app.UseStaticFiles(new StaticFileOptions
            {
                ServeUnknownFileTypes = true,
                DefaultContentType = "application/octet-stream",
                OnPrepareResponse = context =>
                {
                    if (options.AuthMode is not ("authentik" or "split"))
                        context.Context.Response.Headers.CacheControl = "public, immutable, max-age=31536000";
                }
            });
        }

        IResult Document(HttpContext c)
        {
            c.Response.Headers.CacheControl = "private, no-store";
            if (c.Request.RouteValues["collectionId"] is string collectionId)
                Api.RequireCollection(c, collectionId);
            var redirect = DocumentRedirect(c, options);
            if (redirect is not null)
                return Results.LocalRedirect(redirect);
            return shell == null
                ? Results.Text("Build the browser client before serving pages.", statusCode: 503)
                : Results.Content(shell, "text/html");
        }

        foreach (var route in new[]
        {
            "/", "/index.html", "/login", "/demo", "/demo/platform/{platform}", "/demo/platform/{platform}/rom/{fileName}",
            "/library", "/library/collections/{collectionId?}", "/library/favorites", "/library/history", "/library/roms",
            "/library/platform/{platform}", "/library/platform/{platform}/rom/{fileName}"
        })
            app.MapMethods(route, ReadMethods, Document);
        foreach (var language in PageTitles.Locales)
            app.MapMethods("/" + language.ToLowerInvariant(), ReadMethods, Document);
    }

    private static string? DocumentRedirect(HttpContext c, EsWeOptions options)
    {
        var request = c.Request;
        var path = request.Path.Value!.Trim('/');
        if (path == "login" && Api.Current(c) != null)
            return Api.SafeAuthRedirect(c, request.Query["redirect_to"]);
        if (path.Length == 0 || PageTitles.Locale(path) != null)
        {
            if (options.SkipHome || (options.SkipHomeIfLoggedIn && Api.Current(c) != null))
                return $"{request.PathBase}/library";
            if (path == "en")
                throw new ApiError(404, "Not Found");
            if (path.Length == 0)
            {
                var language = PageTitles.Locale(request.Cookies["home-language"]) ?? PageTitles.Detect(request);
                if (language != "en")
                    return $"{request.PathBase}/{language.ToLowerInvariant()}";
            }
        }
        if (request.RouteValues["platform"] is not string platform)
            return null;
        var library = request.Path.StartsWithSegments("/library");
        if (!Api.KnownPlatform(platform) || (!Api.UploadPlatform(platform) && (!library || !options.EnableSharedRomLibrary)))
            throw new ApiError(404, "Not Found");

        if (library && request.RouteValues["fileName"] is string name)
        {
            // Kestrel leaves encoded slashes in route values. Decode the original segment exactly once.
            if (c.Features.Get<IHttpRequestFeature>()?.RawTarget is { Length: > 0 } raw)
            {
                var rawPath = raw.Split('?', 2)[0].TrimEnd('/');
                name = Uri.UnescapeDataString(rawPath[(rawPath.LastIndexOf('/') + 1)..]);
            }
            Api.ResolvePageRom(c, platform, name, request.Query["rom_id"].FirstOrDefault(), out var redirect);
            return redirect;
        }
        return null;
    }

    private static IResult Manifest(HttpContext c)
    {
        var prefix = c.Request.PathBase;
        return Results.Json(new
        {
            background_color = "#0f6cbd",
            description = "The personal retro game collection cabinet in your browser",
            display = "standalone",
            icons = new object[]
            {
                new { sizes = "192x192", src = $"{prefix}/assets/logo/logo-192x192.png?v=2", type = "image/png" },
                new { sizes = "512x512", src = $"{prefix}/assets/logo/logo-512x512.png?v=2", type = "image/png", purpose = "any" },
                new { sizes = "512x512", src = $"{prefix}/assets/logo/maskable-512x512.png?v=2", type = "image/png", purpose = "maskable" }
            },
            id = $"{prefix}/?pwa_version=1",
            lang = "en",
            name = "ES-WE Emulation Station Web Edition",
            scope = $"{prefix}/",
            short_name = "ES-WE",
            start_url = $"{prefix}/library",
            theme_color = "#0f6cbd"
        }, contentType: "application/manifest+json");
    }
}
