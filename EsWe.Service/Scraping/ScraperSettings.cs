using System.Text.Json;

namespace EsWe.Service;

internal sealed class ScraperSettings
{
    private const string FileName = "scraper-settings.json";
    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private readonly Lock settingsLock = new();
    private long version;

    internal sealed class Config(EsWeOptions options, Dictionary<string, string> saved, long version)
    {
        internal long Version { get; } = version;
        internal string Provider { get; } = saved.GetValueOrDefault("provider",
            ValidProvider(options.ScraperProvider) ? options.ScraperProvider : "screenscraper");
        internal string Language { get; } = saved.GetValueOrDefault("language",
            ValidLocale(options.ScraperLanguage) ? options.ScraperLanguage : "en").ToLowerInvariant();
        internal string Region { get; } = saved.GetValueOrDefault("region",
            ValidLocale(options.ScraperRegion) ? options.ScraperRegion : "us").ToLowerInvariant();
        internal string DevId { get; } = saved.GetValueOrDefault("screenScraperDevId", Secret(options.ScreenScraperDevId));
        internal string DevPassword { get; } = saved.GetValueOrDefault("screenScraperDevPassword", Secret(options.ScreenScraperDevPassword));
        internal string User { get; } = saved.GetValueOrDefault("screenScraperUser", Secret(options.ScreenScraperUser));
        internal string Password { get; } = saved.GetValueOrDefault("screenScraperPassword", Secret(options.ScreenScraperPassword));
        internal string ApiKey { get; } = saved.GetValueOrDefault("theGamesDbApiKey", Secret(options.TheGamesDbApiKey));

        private static string Secret(string value) => !string.IsNullOrWhiteSpace(value) &&
            value.Length <= 1024 && !value.Any(char.IsControl) ? value : "";

        internal bool Configured(string provider) => provider switch
        {
            "screenscraper" => DevId != "" && DevPassword != "" && (User == "") == (Password == ""),
            "thegamesdb" => ApiKey != "",
            _ => false
        };
    }

    internal static bool ValidProvider(string provider) => provider is "screenscraper" or "thegamesdb";
    private static bool ValidLocale(string value) => value.Length is 2 or 3 && value.All(char.IsAsciiLetter);

    internal static bool Valid(KeyValuePair<string, string> field) => field.Value != null && field.Key switch
    {
        "provider" => ValidProvider(field.Value),
        "region" or "language" => ValidLocale(field.Value),
        "screenScraperDevId" or "screenScraperDevPassword" or "screenScraperUser" or
            "screenScraperPassword" or "theGamesDbApiKey" => field.Value.Length <= 1024 && !field.Value.Any(char.IsControl),
        _ => false
    };

    internal Config Read(EsWeOptions options, Dictionary<string, string>? changes = null)
    {
        lock (settingsLock)
        {
            try
            {
                var path = Path.Join(options.DataDirectory, FileName);
                if (path == options.DatabasePath) throw new InvalidDataException();
                var saved = Load(path);
                if (changes != null)
                {
                    // Persist explicit overrides only. In particular, don't copy environment secrets to disk.
                    var changed = false;
                    foreach (var (name, value) in changes)
                    {
                        if (string.IsNullOrWhiteSpace(value) || saved.GetValueOrDefault(name) == value) continue;
                        saved[name] = value;
                        changed = true;
                    }
                    if (changed)
                    {
                        Save(options.DataDirectory, saved);
                        Interlocked.Increment(ref version);
                    }
                }
                return new Config(options, saved, version);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                throw new ApiError(503, "Scraper settings storage is unavailable or unsafe");
            }
        }
    }

    internal void RequireCurrent(Config config)
    {
        if (config.Version != Volatile.Read(ref version))
            throw new ApiError(409, "Scraper settings changed; retry the operation", "scraper-settings-changed");
    }

    private static Dictionary<string, string> Load(string path)
    {
        try
        {
            using var file = MountedFs.OpenRead(path);
            var stat = MountedFs.Stat(file);
            if (stat.Links != 1 || (stat.Mode & 0x3f) != 0 || stat.Size > 32 * 1024)
                throw new InvalidDataException();
            var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(file);
            if (saved == null || !saved.All(Valid) || saved.Values.Any(string.IsNullOrWhiteSpace) || MountedFs.Stat(file) != stat)
                throw new InvalidDataException();
            return saved;
        }
        catch (FileNotFoundException)
        {
            return [];
        }
    }

    private static void Save(string directory, Dictionary<string, string> saved)
    {
        if (!OperatingSystem.IsLinux()) throw new InvalidDataException();
        if (!Directory.Exists(directory) && MountedFs.Canonical(directory, allowMissing: true) == directory)
            Directory.CreateDirectory(directory);
        using var parent = MountedFs.OpenDirectory(directory);
        var target = $"/proc/self/fd/{parent.DangerousGetHandle()}/{FileName}";
        var staging = $"{target}.{Guid.NewGuid():N}.new";
        var output = new FileStream(staging, new FileStreamOptions
        {
            Access = FileAccess.Write,
            Mode = FileMode.CreateNew,
            Share = FileShare.None,
            UnixCreateMode = PrivateMode
        });
        try
        {
            using (output)
            {
                // Some mounts ignore UnixCreateMode. Never write credentials to a public staging file.
                var stat = MountedFs.Stat(output);
                if (stat.Links != 1 || File.GetUnixFileMode(output.SafeFileHandle) != PrivateMode)
                    throw new ApiError(503, "Scraper settings require private file permissions", "scraper-permissions");
                JsonSerializer.Serialize(output, saved);
                output.Flush(flushToDisk: true);
            }
            File.Move(staging, target, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
