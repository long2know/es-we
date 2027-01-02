using System.Text.Json.Serialization;

namespace EsWe.Service;

public sealed class EsWeOptions
{
    public string BaseUrl { get; set; } = "/";
    public string DataDirectory { get; set; } = "data";
    public string DatabasePath { get; set; } = "";
    public string StorageDirectory { get; set; } = "";
    public string StorageHost { get; set; } = "";
    public bool AllowCrawler { get; set; }
    public bool SkipHome { get; set; } = true;
    public bool SkipHomeIfLoggedIn { get; set; } = true;
    public int MaxAutoStatesPerRom { get; set; } = 20;
    public int MaxUploadAtOnce { get; set; } = 1000;
    public int MaxRomCount { get; set; }
    public int MaxRomCount2026 { get; set; }

    public bool EnableSharedRomLibrary { get; set; }
    public bool SharedLibraryOnly { get; set; }
    public string SharedRomDirectory { get; set; } = "";
    public string SharedBiosDirectory { get; set; } = "";
    public string EsdeGamelistsDirectory { get; set; } = "";
    public string EsdeMediaDirectory { get; set; } = "";
    public int SharedRomScanInterval { get; set; }
    public bool SharedRomMetadataEnabled { get; set; } = true;
    public string MsleuthHost { get; set; } = "https://msleuth.arianrhodsandlot.workers.dev/";
    public string MsleuthFallbackHost { get; set; } = "https://msleuth.fly.dev/";
    public string ScraperProvider { get; set; } = "screenscraper";
    public string ScraperLanguage { get; set; } = "en";
    public string ScraperRegion { get; set; } = "us";
    [JsonIgnore] public string ScreenScraperDevId { get; set; } = "";
    [JsonIgnore] public string ScreenScraperDevPassword { get; set; } = "";
    [JsonIgnore] public string ScreenScraperUser { get; set; } = "";
    [JsonIgnore] public string ScreenScraperPassword { get; set; } = "";
    [JsonIgnore] public string TheGamesDbApiKey { get; set; } = "";

    public string AuthMode { get; set; } = "default";
    public string AuthentikAdminUid { get; set; } = "";
    public string AuthentikLogoutUrl { get; set; } = "";
    public string AuthentikProxySecret { get; set; } = "";
    public bool AuthentikRequireProxySecret { get; set; } = true;
    public string AuthentikRequiredGroup { get; set; } = "";
    public string LocalProxySecret { get; set; } = "";
    public string OidcClientId { get; set; } = "";
    public string OidcClientSecret { get; set; } = "";
    public string OidcIssuer { get; set; } = "";
    public string OidcRedirectUri { get; set; } = "";
    public string OidcRequiredRole { get; set; } = "";
    public string OidcScopes { get; set; } = "openid profile email";
    public long OidcSessionMaxAge { get; set; } = 28_800_000;
    public string SupabaseAnonKey { get; set; } = "";
    public string SupabaseUrl { get; set; } = "";
    public string SuperviserUserIds { get; set; } = "";

    internal static EsWeOptions Load(IConfiguration configuration, IHostEnvironment environment)
    {
        const string prefix = "RETROASSEMBLY_RUN_TIME_";
        using var values = new ConfigurationManager();
        foreach (var entry in configuration.GetChildren())
        {
            if (entry.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                values[entry.Key[prefix.Length..].Replace("_", "")] = entry.Value;
        }
        values[nameof(BaseUrl)] = configuration["BASE_URL"];
        foreach (var entry in configuration.GetSection("EsWe").GetChildren())
        {
            // Compose leaves optional OIDC settings empty when a different provider is in use.
            if (string.IsNullOrEmpty(entry.Value) &&
                (entry.Key.Equals(nameof(OidcScopes), StringComparison.OrdinalIgnoreCase) ||
                 entry.Key.Equals(nameof(OidcSessionMaxAge), StringComparison.OrdinalIgnoreCase)))
                continue;
            values[entry.Key] = entry.Value;
        }
        foreach (var key in new[] { nameof(MaxRomCount), nameof(MaxRomCount2026) })
        {
            if (values[key] == "")
                values[key] = "0";
        }

        var options = new EsWeOptions
        {
            SkipHome = !environment.IsDevelopment() && configuration["NODE_ENV"] != "development"
        };
        values.Bind(options);
        options.BaseUrl = NormalizeBaseUrl(options.BaseUrl);
        options.DataDirectory = Path.GetFullPath(options.DataDirectory, environment.ContentRootPath);
        options.DatabasePath = options.ResolveDatabasePath();
        options.StorageDirectory = options.StorageDirectory.Length == 0
            ? Path.Combine(options.DataDirectory, "storage")
            : Path.GetFullPath(options.StorageDirectory, environment.ContentRootPath);
        options.SharedLibraryOnly &= options.EnableSharedRomLibrary;
        options.AuthMode = options.ResolveAuthMode(values);
        if (options.OidcSessionMaxAge <= 0)
            options.OidcSessionMaxAge = 28_800_000;
        return options;
    }

    private string ResolveDatabasePath()
    {
        var configured = string.IsNullOrEmpty(DatabasePath) ? "retroassembly.sqlite" : DatabasePath;
        var path = Path.GetFullPath(configured, DataDirectory);
        if (!Path.IsPathFullyQualified(configured))
        {
            var relative = Path.GetRelativePath(DataDirectory, path);
            if (relative is "." or ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(relative))
                throw new InvalidOperationException("A relative DatabasePath must stay under DataDirectory");

            var directory = Path.GetDirectoryName(path);
            while (directory != null && Path.GetRelativePath(DataDirectory, directory) != ".")
            {
                if (new DirectoryInfo(directory).LinkTarget != null)
                    throw new InvalidOperationException("A relative DatabasePath cannot use symbolic links");
                directory = Path.GetDirectoryName(directory);
            }
        }
        if (new FileInfo(path).LinkTarget != null || Directory.Exists(path))
            throw new InvalidOperationException("DatabasePath must be a file, not a directory or symbolic link");
        return path;
    }

    internal static string NormalizeBaseUrl(string? value)
    {
        if (value is null or "" or "/")
            return "/";
        var path = value.EndsWith('/') ? value[..^1] : value;
        if (!path.StartsWith('/') || path.Any(ch => !char.IsAsciiLetterOrDigit(ch) && !"_.~/-".Contains(ch)) ||
            path[1..].Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidOperationException(
                "BASE_URL must be an absolute path of URL-safe segments, without an origin, query or fragment");
        return path;
    }

    private string ResolveAuthMode(IConfiguration supplied)
    {
        if (AuthMode is "authentik" or "external" or "split")
        {
            // Check explicit settings, not the default OIDC scopes or session duration.
            if (supplied.GetChildren().Any(entry => !string.IsNullOrEmpty(entry.Value) &&
                (entry.Key.StartsWith("Oidc", StringComparison.OrdinalIgnoreCase) ||
                 entry.Key.StartsWith("Supabase", StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("Authentik cannot be enabled together with OIDC or Supabase");
            return AuthMode == "split" ? "split" : "authentik";
        }

        if (AuthMode is not ("default" or "local" or "oidc" or "supabase"))
            throw new InvalidOperationException("Unsupported AUTH_MODE");
        if (AuthentikAdminUid != "" || AuthentikLogoutUrl != "" || AuthentikRequiredGroup != "" ||
            AuthentikProxySecret != "" || LocalProxySecret != "")
            throw new InvalidOperationException("Proxy settings require authentik or split mode");
        if (AuthMode == "oidc" || OidcIssuer != "" || OidcClientId != "" || OidcClientSecret != "")
        {
            if (OidcIssuer == "" || OidcClientId == "" || OidcClientSecret == "")
                throw new InvalidOperationException("OIDC issuer, client ID, and client secret must all be set");
            if (OidcIssuer == Api.AuthentikIssuer)
                throw new InvalidOperationException("Reserved identity issuer");
            if (SupabaseAnonKey != "" || SupabaseUrl != "" || AuthMode == "supabase")
                throw new InvalidOperationException("OIDC and Supabase authentication cannot be enabled together");
            return "oidc";
        }
        if (SupabaseAnonKey != "" && SupabaseUrl != "")
            return "supabase";
        if (AuthMode == "supabase")
            throw new InvalidOperationException("Supabase URL and anon key must both be set");
        return "local";
    }
}
