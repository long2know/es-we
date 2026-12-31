using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private sealed class MetadataFailure(string message, bool noMatch = false) : Exception(message)
    {
        internal bool NoMatch { get; } = noMatch;
    }

    private static string MetadataErrorMessage(Exception error) => error switch
    {
        ApiError or MetadataFailure or InvalidDataException => error.Message,
        OperationCanceledException => "Metadata provider timed out",
        HttpRequestException => "Metadata provider request failed",
        IOException or UnauthorizedAccessException => "Mounted source is unavailable or unsafe; rescan required",
        _ => UnexpectedMetadataError(error)
    };

    private static string UnexpectedMetadataError(Exception error)
    {
        // Exception messages may contain provider URLs or private paths.
        Console.Error.WriteLine($"Unexpected mounted metadata exception: {error.GetType().FullName}{Environment.NewLine}{error.StackTrace}");
        return "Metadata provider failed; retry or edit manually";
    }

    private static async Task<byte[]> ReadProviderBytesAsync(HttpResponseMessage response, int limitMiB,
        string label, CancellationToken ct)
    {
        var limit = limitMiB * 1024 * 1024;
        if (response.Content.Headers.ContentLength > limit)
            throw new MetadataFailure($"{label} is missing or larger than {limitMiB} MiB");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var data = new MemoryStream();
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (data.Length + read > limit)
                throw new MetadataFailure($"{label} is larger than {limitMiB} MiB");
            data.Write(buffer, 0, read);
        }
        if (data.Length == 0)
            throw new MetadataFailure($"{label} is empty");
        return data.ToArray();
    }

    private async Task<JsonNode?> RequestMetadataAsync(string operation, JsonObject body, CancellationToken ct)
    {
        var hosts = new[] { Options.MsleuthHost }.Concat(Options.MsleuthFallbackHost.Split(','));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var http = Http.CreateClient("mounted-metadata");
        var lastError = "No metadata provider is configured";
        foreach (var host in hosts.Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            CheckMetadataPolicy();
            if (!Uri.TryCreate(host.Trim(), UriKind.Absolute, out var origin) || origin.Scheme is not ("http" or "https"))
            {
                lastError = "Invalid metadata provider configuration";
                continue;
            }
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, $"api/v1/metadata/{operation}"))
                {
                    Content = JsonContent.Create(body)
                };
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (!response.IsSuccessStatusCode)
                    throw new MetadataFailure($"Metadata provider returned HTTP {(int)response.StatusCode}");
                var bytes = await ReadProviderBytesAsync(response, 2, "Metadata provider response", timeout.Token);
                if (JsonNode.Parse(bytes) is not JsonArray results)
                    throw new MetadataFailure("Invalid metadata provider response");
                return results.Count == 0 ? null : results[0];
            }
            catch (Exception error) when (error is MetadataFailure or HttpRequestException or JsonException or IOException)
            {
                lastError = error is MetadataFailure ? error.Message : "Metadata provider request failed";
            }
        }
        throw new MetadataFailure(lastError);
    }

    private static string? ProviderString(JsonObject? obj, string key) =>
        obj?[key] is JsonValue field && field.TryGetValue<string>(out var value) ? value : null;

    private static bool ValidProviderSection(JsonNode? node, bool libretro)
    {
        if (node == null) return true;
        if (node is not JsonObject section) return false;
        string[] strings = libretro ? ["developer", "genres", "id", "md5", "name", "publisher"] :
            ["developer", "genres", "name", "overview", "publisher", "releaseDate"];
        string[] numbers = libretro ? ["releaseyear", "users"] : ["maxPlayers", "releaseYear"];
        return strings.All(key => section[key] == null || section[key]!.GetValueKind() == JsonValueKind.String) &&
            numbers.All(key => section[key] == null || section[key]!.GetValueKind() is JsonValueKind.String or JsonValueKind.Number) &&
            (libretro || section["databaseId"] == null || section["databaseId"]!.GetValueKind() == JsonValueKind.Number);
    }

    private sealed record ProviderMatch(JsonObject Result)
    {
        internal JsonObject? Launchbox => Result["launchbox"] as JsonObject;
        internal JsonObject? Libretro => Result["libretro"] as JsonObject;

        internal string? Field(string key) => ProviderString(Launchbox, key) is { Length: > 0 } first
            ? first : ProviderString(Libretro, key);
        internal string? Name => Field("name");

        internal long? Number(string first, string second)
        {
            var value = Launchbox?[first];
            if (value == null || value.ToString().Length == 0 ||
                (value.GetValueKind() == JsonValueKind.Number && value.ToString() == "0"))
                value = Libretro?[second];
            return decimal.TryParse(value?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                && n is > 0 and <= 9_007_199_254_740_991 && n == decimal.Truncate(n) ? (long)n : null;
        }

        internal void Apply(RomRow rom)
        {
            rom.GameDescription = ProviderString(Launchbox, "overview");
            rom.GameDeveloper = Field("developer") is { Length: > 0 } dev ? dev : null;
            rom.GameGenres = Field("genres")?.Replace(';', ',');
            rom.GameName = Name;
            rom.GamePlayers = Number("maxPlayers", "users");
            rom.GamePublisher = Field("publisher") is { Length: > 0 } publisher ? publisher : null;
            var date = ProviderString(Launchbox, "releaseDate");
            rom.GameReleaseDate = date is { Length: >= 10 } && date[4] == '-' && date[7] == '-' &&
                DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed.ToUnixTimeMilliseconds() : null;
            rom.GameReleaseYear = Number("releaseYear", "releaseyear");
            rom.LaunchboxGameId = Launchbox?["databaseId"] is JsonValue databaseId && databaseId.TryGetValue<long>(out var id)
                ? id : null;
            rom.LibretroGameId = ProviderString(Libretro, "id");
            var raw = new JsonObject();
            if (Result.ContainsKey("launchbox")) raw["launchbox"] = Launchbox?.DeepClone();
            if (Result.ContainsKey("libretro")) raw["libretro"] = Libretro?.DeepClone();
            rom.RawGameMetadata = raw.ToJsonString();
        }
    }

    private static ProviderMatch? ReadMatch(JsonNode? node)
    {
        if (node == null) return null;
        if (node is not JsonObject match || !ValidProviderSection(match["launchbox"], false) ||
            !ValidProviderSection(match["libretro"], true))
            throw new MetadataFailure("Invalid metadata provider response");
        return new ProviderMatch(match);
    }

    private async Task<ProviderMatch> FindProviderMatchAsync(string platform, JsonObject identification,
        IdentificationRequest? manual, CancellationToken ct)
    {
        if (manual?.LaunchboxId != null || manual?.LibretroId != null)
        {
            var condition = new JsonObject();
            if (manual.LaunchboxId != null) condition["launchboxId"] = manual.LaunchboxId;
            if (manual.LibretroId != null) condition["libretroId"] = manual.LibretroId;
            var body = new JsonObject { ["conditions"] = new JsonArray(condition) };
            var match = ReadMatch(await RequestMetadataAsync("query", body, ct));
            if (!string.IsNullOrEmpty(match?.Name)) return match;
        }
        else
        {
            var outer = identification["name"]!.GetValue<string>();
            var payload = identification["mode"]?.GetValue<string>() == "zip-entry"
                ? Path.GetFileName(identification["payloadName"]?.GetValue<string>()) : null;
            string[] names = manual == null ? UniqueNames(payload, outer) : [manual.Name ?? outer];
            for (var index = 0; index < names.Length; index++)
            {
                var file = new JsonObject { ["name"] = names[index] };
                if (manual == null && index == 0 && identification["md5"] is { } md5)
                    file["md5"] = md5.GetValue<string>();
                var body = new JsonObject { ["files"] = new JsonArray(file), ["platform"] = platform };
                var match = ReadMatch(await RequestMetadataAsync("identify", body, ct));
                if (!string.IsNullOrEmpty(match?.Name)) return match;
            }
        }
        throw new MetadataFailure("No provider match was found; edit the app metadata or retry with a different name", noMatch: true);
    }
}
