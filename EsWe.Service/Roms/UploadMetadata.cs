using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal static partial class Api
{
    private static async Task<JsonObject?> IdentifyUpload(HttpContext c, string platform, string name, string? md5)
    {
        var options = Options(c);
        var hosts = options.MsleuthFallbackHost.Split(',').Prepend(options.MsleuthHost);
        var request = new { files = new[] { new { md5 = md5 ?? "", name } }, platform };
        using var client = c.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("mounted-metadata");
        client.Timeout = TimeSpan.FromSeconds(15);
        client.MaxResponseContentBufferSize = 2 * 1024 * 1024;
        foreach (var host in hosts)
        {
            if (!Uri.TryCreate(host.Trim(), UriKind.Absolute, out var origin) || origin.Scheme is not ("http" or "https"))
                continue;
            try
            {
                var uri = new Uri(origin, "api/v1/metadata/identify");
                using var response = await client.PostAsJsonAsync(uri, request, c.RequestAborted);
                if (!response.IsSuccessStatusCode)
                    continue;
                var results = await response.Content.ReadFromJsonAsync<JsonArray>(c.RequestAborted);
                if (results is not null)
                    return results.FirstOrDefault() as JsonObject;
            }
            catch (Exception error) when (!c.RequestAborted.IsCancellationRequested &&
                error is HttpRequestException or IOException or JsonException or OperationCanceledException)
            {
                // Identification is optional for uploads. Try the next configured host before storing without it.
            }
        }
        return null;
    }

    private static void ApplyUploadMetadata(RomRow rom, JsonObject? match)
    {
        var launchbox = match?["launchbox"] as JsonObject;
        var libretro = match?["libretro"] as JsonObject;
        if (launchbox is null && libretro is null)
            return;

        var raw = new JsonObject();
        foreach (var key in new[] { "launchbox", "libretro" })
        {
            if (!match!.TryGetPropertyValue(key, out var section))
                continue;
            if (section is JsonObject obj)
                foreach (var field in obj.Where(pair => pair.Value is null).Select(pair => pair.Key).ToArray())
                    obj.Remove(field);
            raw[key] = section?.DeepClone();
        }
        rom.RawGameMetadata = raw.ToJsonString();

        string? Field(string key) => launchbox?[key]?.ToString() is { Length: > 0 } text ? text : libretro?[key]?.ToString();
        static string? Genres(JsonNode? list, char separator) =>
            list is null ? null : string.Join(',', list.ToString().Split(separator, StringSplitOptions.TrimEntries));
        rom.GameName = Field("name");
        rom.GameDeveloper = Field("developer");
        rom.GamePublisher = Field("publisher");
        rom.GameGenres = Genres(launchbox?["genres"], ';') is { Length: > 0 } primary
            ? primary : Genres(libretro?["genres"], ',');
        var players = launchbox?["maxPlayers"];
        if (players is null || players.ToString() == "" || players.GetValueKind() == JsonValueKind.Number && players.ToString() == "0")
            players = libretro?["users"];
        rom.GamePlayers = RomInteger(players?.ToString());
        rom.LaunchboxGameId = RomInteger(launchbox?["databaseId"]?.ToString());
        rom.LibretroGameId = libretro?["id"]?.ToString();

        var date = launchbox?["releaseDate"]?.ToString();
        var year = RomInteger(launchbox?["releaseYear"]?.ToString());
        if (DateTimeOffset.TryParseExact(date, ["yyyy", "yyyy-MM", "yyyy-MM-dd", "yyyy-MM-dd'T'HH:mmK",
            "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
        {
            rom.GameReleaseDate = parsed.ToUnixTimeMilliseconds();
            if (year is null or 0)
                year = parsed.UtcDateTime.Year;
        }
        if (year is null or 0)
            year = RomInteger(libretro?["releaseyear"]?.ToString());
        rom.GameReleaseYear = year is 0 ? null : year;
    }
}
