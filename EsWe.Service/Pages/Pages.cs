using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;

namespace EsWe.Service;

internal static partial class Api
{
    internal static void MapPages(RouteGroupBuilder api)
    {
        api.MapGet("/page", (HttpContext c) =>
        {
            c.Response.Headers.CacheControl = "private, no-store";
            var paths = c.Request.Query["path"];
            return Results.Json(new PageLoader(c, paths.Count == 1 ? paths[0] : null).Load());
        });
    }

    internal static string LegacyPlatformPath(HttpContext c, RomRow rom)
    {
        // Match generatePath: preserve URL path punctuation, not embedded slashes or literal percent escapes.
        var path = new PathString("/" + rom.FileName.Replace("%", "%25")).ToUriComponent();
        var name = path[1..].Replace("/", "%2F");
        return PagePath(Options(c), $"/library/platform/{rom.Platform}/rom/{name}?rom_id={Uri.EscapeDataString(rom.Id)}");
    }

    private static string PagePath(EsWeOptions options, string path) =>
        options.BaseUrl == "/" ? path : options.BaseUrl + path;

    private sealed partial class PageLoader
    {
        private readonly HttpContext c;
        private readonly EsWeOptions options;
        private readonly UserInfo? user;
        private readonly string authMode;
        private readonly string target;
        private readonly string[] route;
        private readonly bool isHome;
        private readonly string detected;
        private readonly string language;
        private readonly bool legacy;
        private readonly JsonObject? mountedLibrary;
        private readonly JsonObject preference;
        private readonly Dictionary<string, string> query = new(StringComparer.Ordinal);

        internal PageLoader(HttpContext c, string? target, bool legacy = false)
        {
            if (target is null || !target.StartsWith('/') ||
                target.StartsWith("//", StringComparison.Ordinal) || target.Contains('#') || target.Any(char.IsControl))
                throw new ApiError(400, "Expected a local page path");

            this.c = c;
            this.target = target;
            this.legacy = legacy;
            options = Options(c);
            user = Current(c);
            authMode = EffectiveAuthMode(c);

            // Split before decoding: a mounted filename can contain encoded '/', '?', '#' and '%'.
            var url = target.Split('?', 2);
            var path = url[0].TrimEnd('/');
            route = path.Length == 0 ? [] : path[1..].Split('/').Select(Uri.UnescapeDataString).ToArray();
            if (route.Any(part => part is "" or "." or ".." || part.Contains('\\') || part.Any(char.IsControl)))
                throw new ApiError(400, "Invalid page path");
            if (url.Length == 2)
                foreach (var pair in new QueryStringEnumerable(url[1]))
                    query.TryAdd(pair.DecodeName().ToString(), pair.DecodeValue().ToString());

            detected = PageTitles.Detect(c.Request);
            // A scan finishing during page assembly must not mark older BIOS or shelf data as refreshed.
            if (!legacy && options.EnableSharedRomLibrary && user is not null)
                mountedLibrary = c.RequestServices.GetRequiredService<MountedLibrary>().Status();
            preference = Preference(c);
            isHome = route is [] || (route is [var locale] && PageTitles.Locale(locale) is not null);
            language = route switch
            {
                ["library" or "demo", ..] => PreferredLanguage(preference, detected),
                _ when isHome => PageTitles.Locale(route.FirstOrDefault()) ?? "en",
                _ => detected
            };
        }

        internal JsonObject Load()
        {
            var data = ReadPage();
            return data.ContainsKey("redirect") ? data : WithCommon(data);
        }

        private JsonObject ReadPage()
        {
            if (route is ["library", ..] && user is null)
            {
                var login = PublicPath("/login");
                if (target != "/library")
                    login = QueryHelpers.AddQueryString(login, "redirect_to", PublicPath(target));
                return Redirect(login);
            }

            // Provider handshakes and logout require document navigation to the auth middleware.
            if (route is ["logout"] or ["login", "oidc" or "google"] or ["login", "oidc", "callback"])
                return Redirect(PublicPath(target));

            return route switch
            {
                ["login"] => Login(),
                ["library", .. var rest] => Library(rest),
                ["demo"] => Demo(),
                ["demo", "platform", var platform] => Demo(platform),
                ["demo", "platform", var platform, "rom", var file] => Demo(platform, file),
                _ when isHome => Home(route.FirstOrDefault(), detected),
                _ => throw new ApiError(404, "Page not found")
            };
        }

        private JsonObject WithCommon(JsonObject data)
        {
            var host = c.Request.Host.Value ?? "";
            data["authMode"] = authMode;
            data["basePath"] = options.BaseUrl;
            data["cookieConsentStatus"] = c.Request.Cookies["cookie-consent-status"];
            data["currentUser"] = PageUser();
            data["detectedLanguage"] = detected;
            data["env"] = PublicEnvironment();
            data["headElements"] = isHome ? AlternateLinks() : new JsonArray();
            data["isHome"] = isHome;
            data["isLikelyDesktop"] = c.Request.Headers["sec-ch-ua-mobile"] != "?1";
            data["isOfficialHost"] = host.Equals("retroassembly.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("-retroassembly.arianrhodsandlot.workers.dev", StringComparison.OrdinalIgnoreCase);
            data["language"] = language;
            data["mountedLibrary"] = mountedLibrary;
            data["preference"] ??= legacy && user is null ? null : preference;
            // The original single-fetch client uses "node" as its non-Worker capability flag.
            data["runtimeKey"] = legacy ? "node" : "dotnet";
            data["title"] ??= "";
            return data;
        }

        private JsonObject? PageUser()
        {
            if (user is null)
                return null;
            var profile = Wire(user);
            if (authMode == "supabase" && SupabaseCreatedAt(c) is { } createdAt)
                profile["created_at"] = createdAt;
            return profile;
        }

        private static string PreferredLanguage(JsonObject preference, string detected)
        {
            var value = PreferenceText(preference["ui"]?["language"]);
            if (value is null or "" or "auto")
                return detected;
            return PageTitles.Locales.Contains(value) ? value : "en";
        }

        private JsonObject PublicEnvironment()
        {
            static string Flag(bool value) => value ? "true" : "false";
            static string Limit(int value) => value == 0 ? "" : value.ToString(CultureInfo.InvariantCulture);

            return new JsonObject
            {
                ["RETROASSEMBLY_RUN_TIME_ENABLE_SHARED_ROM_LIBRARY"] = Flag(options.EnableSharedRomLibrary),
                ["RETROASSEMBLY_RUN_TIME_MAX_AUTO_STATES_PER_ROM"] = options.MaxAutoStatesPerRom.ToString(CultureInfo.InvariantCulture),
                ["RETROASSEMBLY_RUN_TIME_MAX_ROM_COUNT"] = Limit(options.MaxRomCount),
                ["RETROASSEMBLY_RUN_TIME_MAX_ROM_COUNT_2026"] = Limit(options.MaxRomCount2026),
                ["RETROASSEMBLY_RUN_TIME_MAX_UPLOAD_AT_ONCE"] = options.MaxUploadAtOnce.ToString(CultureInfo.InvariantCulture),
                ["RETROASSEMBLY_RUN_TIME_SHARED_LIBRARY_ONLY"] = Flag(options.EnableSharedRomLibrary && options.SharedLibraryOnly),
                ["RETROASSEMBLY_RUN_TIME_SHARED_ROM_METADATA_ENABLED"] = Flag(options.SharedRomMetadataEnabled)
            };
        }

        private string PublicPath(string path) => PagePath(options, path);
        private string HomePath(string code) => PublicPath(code == "en" ? "/" : "/" + code.ToLowerInvariant());
        private static JsonObject Redirect(string path) => new() { ["redirect"] = path };
        private string Text(string key) => PageTitles.Get(language, key);

        private JsonArray AlternateLinks()
        {
            var links = new JsonArray();
            foreach (var code in PageTitles.Locales)
            {
                var href = UriHelper.BuildAbsolute(c.Request.Scheme, c.Request.Host, path: HomePath(code));
                links.Add(new JsonObject
                {
                    ["type"] = "link",
                    ["props"] = new JsonObject
                    {
                        ["href"] = href,
                        ["hrefLang"] = code,
                        ["key"] = code,
                        ["rel"] = "alternate"
                    }
                });
            }
            return links;
        }

        private JsonObject Home(string? code, string detected)
        {
            if (options.SkipHome || (user is not null && options.SkipHomeIfLoggedIn))
                return Redirect(PublicPath("/library"));
            if (code is null)
            {
                var homeLanguage = PageTitles.Locale(c.Request.Cookies["home-language"]) ?? detected;
                if (homeLanguage != "en")
                    return Redirect(HomePath(homeLanguage));
            }
            else if (code == "en")
                throw new ApiError(404, "Page not found");
            return new JsonObject { ["title"] = "ES-WE" };
        }

        private JsonObject Login()
        {
            var redirectTo = SafeAuthRedirect(c, query.GetValueOrDefault("redirect_to"));
            if (user is not null)
                return Redirect(redirectTo);
            var formType = authMode switch
            {
                "oidc" => "oidc",
                "supabase" => "oauth",
                "local" => ManagedOwnerId(c) is null ? "register" : "login",
                _ => throw new ApiError(401, "Authentication required")
            };
            var data = new JsonObject { ["formType"] = formType, ["redirectTo"] = redirectTo, ["title"] = Text("auth.login") };
            var error = query.GetValueOrDefault("error");
            if (formType == "oidc" && !string.IsNullOrEmpty(error))
                data["error"] = new JsonObject { ["message"] = Text("auth." + error) };
            else if (formType == "oauth" && error == "oauth_callback_failed")
                data["error"] = new JsonObject { ["message"] = Text("auth.oidc_callback_failed") };
            return data;
        }

        private JsonObject Demo(string? platform = null, string? file = null)
        {
            if (platform is not null && !UploadPlatform(platform))
                throw new ApiError(404, "Platform not found");
            var preference = PlatformRegistry.DefaultPreference();
            preference["ui"]!["platforms"] = new JsonArray("gba", "gbc", "genesis", "nes", "snes");
            var data = new JsonObject { ["preference"] = preference };
            var games = DemoGame.Catalog.Where(game => platform is null || game.Platform == platform);
            if (file is not null)
            {
                var game = games.FirstOrDefault(item => item.FileName == file) ?? throw new ApiError(404, "ROM not found");
                data["rom"] = JsonSerializer.SerializeToNode(game, JsonSerializerOptions.Web);
                data["title"] = $"{game.FileName} (Demo)";
                return data;
            }
            if (platform is not null)
                data["platform"] = platform;
            data["roms"] = JsonSerializer.SerializeToNode(games, JsonSerializerOptions.Web);
            data["count"] = 0;
            data["platformCount"] = 0;
            data["pagination"] = new JsonObject { ["current"] = 1, ["pages"] = 1, ["size"] = 0, ["total"] = 0 };
            data["title"] = platform is null ? Text("home.liveDemo") : Text("platform." + platform) + " (Demo)";
            return data;
        }

        private sealed record DemoGame(string Id, string FileName, string Name, string Platform, string GameDescription)
        {
            internal static readonly DemoGame[] Catalog = PageAssets.Read<DemoGame[]>("demo");
        }

        private JsonObject Library(string[] route)
        {
            var recent = TakeRoms(History(c, pageSize: 20));
            var data = route switch
            {
                [] => LibraryHome(recent),
                ["collections"] => new JsonObject { ["collections"] = Collections(c), ["title"] = Text("nav.collections") },
                ["collections", var id] => Collection(id),
                ["history"] => LaunchHistory(),
                ["roms"] => Grid(),
                ["favorites"] => Grid(favorites: true),
                ["platform", var platform] => Grid(platform),
                ["platform", var platform, "rom", var file] => Game(platform, file),
                _ => throw new ApiError(404, "Page not found")
            };
            if (!data.ContainsKey("redirect"))
            {
                data["canRestoreMountedGames"] = options.EnableSharedRomLibrary && IsAdmin(c);
                data["recentlyLaunchedRoms"] = recent;
            }
            return data;
        }

        private static JsonArray TakeRoms(JsonObject list)
        {
            var roms = list["roms"]!.AsArray();
            list.Remove("roms");
            return roms;
        }

        private JsonObject LibraryHome(JsonArray recent)
        {
            var saved = RecentlySaved(c, 1);
            var added = TakeRoms(ListRoms(c, pageSize: 20, orderBy: "added", direction: "desc"));
            var favorites = TakeRoms(ListRoms(c, favorite: true, pageSize: 20));
            var rom = saved.FirstOrDefault() ?? recent.FirstOrDefault() ?? added.FirstOrDefault();
            var playback = rom is null ? null : Playback(c, RequireRom(c, rom["id"]!.GetValue<string>()));
            return new JsonObject
            {
                ["core"] = playback?["core"]?.DeepClone(),
                ["favoriteRoms"] = favorites,
                ["newAddedRoms"] = added,
                ["recentlySavedRoms"] = saved,
                ["rom"] = rom?.DeepClone(),
                ["state"] = playback?["state"]?.DeepClone()
            };
        }

        private int PageNumber(bool truncate = false)
        {
            if (!double.TryParse(query.GetValueOrDefault("page"), NumberStyles.Float, CultureInfo.InvariantCulture, out var page) ||
                page is not (>= 1 and <= 9_007_199_254_740_991) || (!truncate && page != Math.Truncate(page)))
                return 1;
            return (int)Math.Min(page, int.MaxValue);
        }

        private JsonObject Collection(string id)
        {
            var data = CollectionGames(c, id, PageNumber());
            if (data?["collection"]?["name"] is not { } name)
                throw new ApiError(404, "Collection not found");
            data["title"] = name.GetValue<string>();
            return data;
        }

        private JsonObject LaunchHistory()
        {
            var page = PageNumber(truncate: true);
            var data = History(c, page);
            data["page"] = page;
            data["title"] = Text("nav.history");
            return data;
        }

        private JsonObject Grid(string? platform = null, bool favorites = false)
        {
            if (platform is not null && (!KnownPlatform(platform) || (!UploadPlatform(platform) && !options.EnableSharedRomLibrary)))
                throw new ApiError(404, "Platform not found");
            var sort = query.GetValueOrDefault("sort") switch
            {
                "added" => "added",
                "released" => "released",
                "title" when platform is not null => "title",
                _ => "name"
            };
            var direction = query.GetValueOrDefault("direction") == "desc" ? "desc" : "asc";
            var favorite = favorites || query.GetValueOrDefault("favorite") == "1";
            var filter = query.GetValueOrDefault("filter", "").Trim();
            if (filter.Length > 128)
                filter = filter[..128].TrimEnd();
            var initial = platform is not null && query.GetValueOrDefault("initial") is [var letter] &&
                (char.IsAsciiLetter(letter) || letter == '#') ? char.ToUpperInvariant(letter).ToString() : "";
            var data = ListRoms(c, platform, favorite, PageNumber(), orderBy: sort, direction: direction,
                gameFilter: platform is null ? null : filter, initial: initial);
            if (platform is not null)
            {
                data["favorite"] = favorite;
                data["gameFilter"] = filter;
                data["gameInitial"] = initial;
                data["gameSort"] = sort;
                data["platform"] = platform;
                data["title"] = Text("platform." + platform);
            }
            else if (favorites)
                data["title"] = Text("nav.favorites");
            else
            {
                using var db = Open(c);
                data["platformCount"] = db.ExecuteScalar<int>(
                    $"SELECT COUNT(DISTINCT r.platform) FROM roms r WHERE {Visible(c)} AND r.platform IN @Platforms",
                    new { OwnerId = OwnerId(c), Platforms = EnabledPlatforms(c) });
                data["title"] = Text("common.games");
            }
            return data;
        }

        private JsonObject Game(string platform, string fileName)
        {
            var rom = ResolvePageRom(c, platform, fileName, query.GetValueOrDefault("rom_id"), out var redirect);
            if (redirect is not null)
                return Redirect(redirect);
            var displayed = DisplayRom(c, rom);
            var data = Playback(c, rom);
            data["rom"] = displayed;
            data["title"] = PageTitles.Rom(displayed);
            return data;
        }
    }
}
