using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Config = EsWe.Service.ScraperSettings.Config;

namespace EsWe.Service;

internal sealed partial class Scraper
{
    private async Task<Candidate[]> GamesLookupAsync(Config config, int platform, string title, bool includeMetadata,
        CancellationToken ct)
    {
        var response = await ProviderJsonAsync(config, GamesRoot + "v1.1/Games/ByGameName", new()
        {
            ["apikey"] = config.ApiKey,
            ["name"] = title,
            ["filter[platform]"] = platform.ToString(CultureInfo.InvariantCulture),
            ["fields"] = "players,publishers,genres,overview,platform",
            ["include"] = "boxart"
        }, ct);
        if (response.ValueKind == JsonValueKind.Undefined) return [];
        var data = Field(response, "data");
        var results = Field(data, "games");
        if (results.ValueKind != JsonValueKind.Array)
        {
            if (Text(Field(data, "count")) == "0") return [];
            throw ProviderFailure();
        }
        if (results.GetArrayLength() > 100) throw ProviderFailure();
        var games = results.EnumerateArray().Where(game => Integer(Field(game, "platform")) == platform &&
            Integer(Field(game, "id")) > 0).ToArray();
        var boxart = Field(Field(response, "include"), "boxart");
        var names = new Dictionary<(string, int), string>();
        if (includeMetadata && games.Length > 0)
        {
            await GamesNamesAsync(config, games, "developers", "Developers/ByDeveloperID", names, ct);
            await GamesNamesAsync(config, games, "publishers", "Publishers/ByPublisherID", names, ct);
            await GamesNamesAsync(config, games, "genres", "Genres/ByGenreID", names, ct);
        }
        var key = GameCatalog.Normalize(title);
        var complete = Field(Field(response, "pages"), "next").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null;
        var candidates = new List<Candidate>();
        foreach (var game in games)
        {
            string? Value(string field) => Text(Field(game, field));
            string Names(string field) => string.Join(", ", Items(Field(game, field))
                .Select(id => names.GetValueOrDefault((field, Integer(id)))).OfType<string>().Distinct());
            var name = SafeText(config, Value("game_title"));
            if (name == null) continue;
            var metadata = Metadata(config, name, Value("overview"), Names("developers"), Names("publishers"),
                Names("genres"), Value("release_date"), Value("players"));
            var cover = GamesCover(boxart, Value("id")!);
            candidates.Add(new(metadata, cover == null ? [] : [cover], complete && key != "" && GameCatalog.Normalize(name) == key));
        }
        return candidates.ToArray();
    }

    private async Task GamesNamesAsync(Config config, JsonElement[] games, string field, string endpoint,
        Dictionary<(string, int), string> names, CancellationToken ct)
    {
        var ids = games.SelectMany(game => Items(Field(game, field))).Select(Integer)
            .Where(id => id > 0).Distinct().Take(100);
        var missing = new List<int>();
        foreach (var id in ids)
        {
            if (mediaCache.TryGetValue((field, id), out string? name) && name != null) names[(field, id)] = name;
            else missing.Add(id);
        }
        if (missing.Count == 0) return;

        var result = await ProviderJsonAsync(config, GamesRoot + "v1/" + endpoint,
            new() { ["apikey"] = config.ApiKey, ["id"] = string.Join(',', missing) }, ct);
        var lookup = Field(Field(result, "data"), field);
        foreach (var id in missing)
        {
            var item = Field(lookup, id.ToString(CultureInfo.InvariantCulture));
            if (Integer(Field(item, "id")) != id || SafeText(config, Text(Field(item, "name")), 512) is not { } name)
                continue;
            names[(field, id)] = name;
            mediaCache.Set((field, id), name, new MemoryCacheEntryOptions()
                .SetSize(128 + name.Length * 2).SetAbsoluteExpiration(TimeSpan.FromHours(4)));
        }
    }

    private static RemoteAsset? GamesCover(JsonElement boxart, string id)
    {
        if (Text(Field(Field(boxart, "base_url"), "original")) != ArtRoot) return null;
        foreach (var item in Items(Field(Field(boxart, "data"), id)))
        {
            if (Text(Field(item, "type")) != "boxart" || Text(Field(item, "side")) != "front" ||
                Text(Field(item, "filename")) is not { Length: <= 512 } path || !Storage.ValidId(path) ||
                !Uri.TryCreate(ArtRoot + path, UriKind.Absolute, out var url) || !AllowedMedia(url, "thegamesdb", "covers"))
                continue;
            return new("covers", url);
        }
        return null;
    }
}
