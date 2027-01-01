using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Config = EsWe.Service.ScraperSettings.Config;

namespace EsWe.Service;

internal sealed partial class Scraper
{
    private sealed record RemoteAsset(string Kind, Uri Url)
    {
        internal string Id { get; } = NewId();
    }

    private sealed record Candidate(JsonObject Metadata, RemoteAsset[] Media, bool Confident);
    private static readonly Regex RomTags = new(@"(?:\s*(?:\([^()]*\)|\[[^\[\]]*\]))+$", RegexOptions.NonBacktracking);
    private static readonly Regex HostPath = new(@"(?:^|\s)(?:\.\./|/[^/\s]+/)", RegexOptions.NonBacktracking);

    private static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var field) ? field : default;

    private static IEnumerable<JsonElement> Items(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    private static string? Text(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object) value = Field(value, "text");
        return value.ValueKind is JsonValueKind.String or JsonValueKind.Number ? value.ToString().Trim() : null;
    }

    private static int Integer(JsonElement value) =>
        int.TryParse(Text(value), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    private static string? SafeText(Config config, string? value, int limit = 4096)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > limit || value.Contains("://") || value.Contains('\\') ||
            value.StartsWith('/') || HostPath.IsMatch(value) || value.Contains("screenscraper.fr", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("thegamesdb.net", StringComparison.OrdinalIgnoreCase))
            return null;
        foreach (var secret in new[] { config.DevId, config.DevPassword, config.User, config.Password, config.ApiKey })
            if (secret != "" && (value == secret || secret.Length >= 4 && value.Contains(secret, StringComparison.Ordinal)))
                return null;
        try
        {
            return XmlConvert.VerifyXmlChars(value);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static JsonObject Metadata(Config config, string title, string? description, string? developer,
        string? publisher, string? genres, string? date, string? players)
    {
        var metadata = new JsonObject { ["gameName"] = title };
        if (SafeText(config, description, 65_536) is { } desc) metadata["gameDescription"] = desc;
        if (SafeText(config, developer) is { } dev) metadata["gameDeveloper"] = dev;
        if (SafeText(config, publisher) is { } pub) metadata["gamePublisher"] = pub;
        if (SafeText(config, genres) is { } genre) metadata["gameGenres"] = genre.Replace(';', ',');
        if (DateTimeOffset.TryParseExact(date, ["yyyy-MM-dd", "yyyy"], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var release))
            metadata["gameReleaseDate"] = release.ToUnixTimeMilliseconds();
        var range = players?.Split('-', StringSplitOptions.TrimEntries);
        if (range is { Length: 1 or 2 } &&
            int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var min) &&
            int.TryParse(range[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var max) &&
            min > 0 && max >= min && max <= 999)
            metadata["gamePlayers"] = max;
        return metadata;
    }

    private async Task<Candidate[]> LookupAsync(ScrapeTarget target, string provider, Config config, string? query,
        bool batch, bool includeMetadata, CancellationToken ct)
    {
        var platform = target.PlatformId(provider);
        var title = query;
        if (string.IsNullOrWhiteSpace(title))
        {
            var filename = Path.GetFileNameWithoutExtension(target.Rom.FileName);
            title = RomTags.Replace(filename, "").Replace('_', ' ').Trim();
            var payload = await library.ScrapePayloadAsync(target, provider == "screenscraper", ct);
            if (provider == "screenscraper" && payload != null)
            {
                var game = await ScreenLookupAsync(config, platform, null, payload, ct);
                if (ScreenCandidate(game, config, platform, title, payload) is { } candidate &&
                    (!batch || candidate.Confident))
                    return [candidate];
            }
        }
        if (string.IsNullOrWhiteSpace(title) || title.Length > 255 || title.Any(char.IsControl))
            return [];
        if (provider == "thegamesdb")
            return await GamesLookupAsync(config, platform, title, includeMetadata, ct);
        var games = await ScreenLookupAsync(config, platform, title, null, ct);
        if (games.ValueKind == JsonValueKind.Undefined) return [];
        if (games.ValueKind != JsonValueKind.Array || games.GetArrayLength() > 30) throw ProviderFailure();
        return games.EnumerateArray().Select(game => ScreenCandidate(game, config, platform, title, null))
            .OfType<Candidate>().ToArray();
    }
}
