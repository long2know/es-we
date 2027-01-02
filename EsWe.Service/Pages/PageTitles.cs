using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EsWe.Service;

internal static class PageAssets
{
    internal static T Read<T>(string name) where T : class
    {
        using var stream = typeof(PageAssets).Assembly.GetManifestResourceStream(typeof(PageAssets), $"Pages.{name}.json")
            ?? throw new InvalidOperationException($"Missing Pages/{name}.json");
        return JsonSerializer.Deserialize<T>(stream, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException($"Invalid Pages/{name}.json");
    }
}

internal static class PageTitles
{
    private static readonly Dictionary<string, Dictionary<string, string>> Translations =
        PageAssets.Read<Dictionary<string, Dictionary<string, string>>>("titles");

    internal static IEnumerable<string> Locales => Translations.Keys;

    internal static string? Locale(string? value) =>
        Locales.FirstOrDefault(code => code.Equals(value, StringComparison.OrdinalIgnoreCase));

    internal static string Detect(HttpRequest request) =>
        request.GetTypedHeaders().AcceptLanguage
            .Where(item => item.Quality is not <= 0)
            .OrderByDescending(item => item.Quality ?? 1)
            .Select(item => Locale(item.Value.Value))
            .FirstOrDefault(code => code is not null) ?? "en";

    internal static string Get(string language, string key) =>
        Translations[language].GetValueOrDefault(key) ?? Translations["en"].GetValueOrDefault(key) ?? key;

    internal static string Rom(JsonObject rom)
    {
        var platform = rom["platform"]!.GetValue<string>();
        var fileName = rom["fileName"]!.GetValue<string>();
        var name = rom["gameName"]?.GetValue<string>();
        if (platform == "arcade" && string.IsNullOrEmpty(name))
            name = rom["rawGameMetadata"]?["libretro"]?["name"]?.GetValue<string>();
        return Rom(platform, fileName, name);
    }

    internal static string Rom(string platform, string fileName, string? name)
    {
        var amiga = platform is "amiga" or "amiga600" or "amiga1200" or "amigacd32" or "cdtv";
        if (amiga && !string.IsNullOrEmpty(name))
            return name;
        if (string.IsNullOrEmpty(name))
        {
            var leaf = fileName[(fileName.LastIndexOf('/') + 1)..];
            var dot = leaf.LastIndexOf('.');
            name = dot > 0 ? leaf[..dot] : leaf;
            if (amiga)
            {
                // GoodCodes consumes one extension. Preserve version suffixes like "v1.2" on Amiga.
                name = TosecPublisher.Replace(name, "", 1);
                if (dot > 0)
                    name += leaf[dot..].ToLowerInvariant();
            }
        }

        name = RoundTags.Replace(SquareTags.Replace(name, ""), "").Trim();
        return Extension.Replace(name, "");
    }

    private static readonly Regex TosecPublisher = new(@"\([0-9]{4}\)\([^()]*\)", RegexOptions.NonBacktracking);
    private static readonly Regex SquareTags = new(@"\[.*\]", RegexOptions.NonBacktracking);
    private static readonly Regex RoundTags = new(@"\(.*\)", RegexOptions.NonBacktracking);
    private static readonly Regex Extension = new(@"\s*\.[a-z0-9]+$", RegexOptions.NonBacktracking);
}
