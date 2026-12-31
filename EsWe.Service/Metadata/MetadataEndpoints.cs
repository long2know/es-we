using System.Text.Json;

namespace EsWe.Service;

internal sealed record IdentificationRequest(long? LaunchboxId, string? LibretroId, string? Name);

internal static partial class Api
{
    internal static void MapMetadata(RouteGroupBuilder api)
    {
        api.MapPost("/mounted-library/metadata", (HttpContext c, MountedLibrary library) =>
            StartMetadataAsync(c, library, artworkOnly: false));
        api.MapPost("/mounted-library/artwork", (HttpContext c, MountedLibrary library) =>
            StartMetadataAsync(c, library, artworkOnly: true));
        api.MapGet("/roms/{id}/match", SearchMetadataAsync);
        api.MapPost("/roms/{id}/match", ApplyMetadataAsync);
        api.MapPost("/roms/{id}/identify", IdentifyMetadataAsync);
        api.MapPost("/roms/{id}/retry-artwork", RetryMetadataArtworkAsync);
    }

    private static RomRow EditableMountedRom(HttpContext c, string id, bool identify = false)
    {
        var rom = RequireRom(c, id, editable: true);
        if (rom.MountedSource == null || !Options(c).EnableSharedRomLibrary)
            throw new ApiError(400, $"This {(identify ? "identification" : "metadata")} endpoint requires a mounted ROM");
        return rom;
    }

    private static async Task<JsonElement> MetadataBodyAsync(HttpContext c) =>
        c.Request.HasJsonContentType()
            ? await c.Request.ReadFromJsonAsync<JsonElement>(c.RequestAborted)
            : JsonSerializer.SerializeToElement(new { });

    private static IResult? ValidateMetadataObject(JsonElement body, params string[] allowed)
    {
        if (body.ValueKind != JsonValueKind.Object)
            return InvalidField(null, "Invalid input: expected object", "invalid_type");
        if (allowed.Length == 0) return null;
        var keys = body.EnumerateObject().Select(field => field.Name).Except(allowed).ToArray();
        if (keys.Length == 0) return null;
        var message = $"Unrecognized key{(keys.Length == 1 ? "" : "s")}: {string.Join(", ", keys.Select(key => JsonSerializer.Serialize(key)))}";
        return InvalidFields([new { code = "unrecognized_keys", keys, path = Array.Empty<string>(), message }]);
    }

    private static async Task<IResult> StartMetadataAsync(HttpContext c, MountedLibrary library, bool artworkOnly)
    {
        var body = await MetadataBodyAsync(c);
        var error = artworkOnly ? ValidateMetadataObject(body, "platform") :
            ValidateMetadataObject(body, "platform", "retryArtwork");
        if (error != null) return error;
        string? platform = null;
        if (body.TryGetProperty("platform", out var scope))
        {
            if (scope.ValueKind != JsonValueKind.String || !KnownPlatform(scope.GetString()!))
                return InvalidField("platform");
            platform = scope.GetString();
        }
        var retry = false;
        if (body.TryGetProperty("retryArtwork", out var retryValue))
        {
            if (retryValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return InvalidField("retryArtwork", "Invalid input: expected boolean", "invalid_type");
            retry = retryValue.GetBoolean();
        }
        library.CheckMetadataPolicy(repair: false);
        library.ScheduleMetadata(platform, retry, artworkOnly);
        return Results.Json(library.Status());
    }

    private static async Task<IResult> SearchMetadataAsync(HttpContext c, string id, MountedLibrary library)
    {
        var values = c.Request.Query["query"];
        if (!c.Request.Query.Keys.Contains("query", StringComparer.Ordinal) || values.Count != 1)
            return InvalidField("query", "Invalid input: expected string", "invalid_type");
        var query = values.ToString().Trim();
        if (query.Length is 0 or > 120)
            return InvalidField("query", "Expected a query of 1 to 120 characters", query.Length == 0 ? "too_small" : "too_big");
        c.Response.Headers.CacheControl = "private, no-store";
        var result = await library.SearchMatchesAsync(EditableMountedRom(c, id), query, c.RequestAborted);
        return Results.Json(result);
    }

    private static string? MetadataDigest(JsonElement body, string key) =>
        body.TryGetProperty(key, out var node) && node.ValueKind == JsonValueKind.String &&
        node.GetString() is { Length: 64 } digest && digest.All(char.IsAsciiHexDigitLower) ? digest : null;

    private static async Task<IResult> ApplyMetadataAsync(HttpContext c, string id, MountedLibrary library)
    {
        var body = await MetadataBodyAsync(c);
        if (ValidateMetadataObject(body, "candidateId", "snapshot", "intent") is { } error) return error;
        if (MetadataDigest(body, "candidateId") is not { } candidate)
            return InvalidField("candidateId", "Invalid string: must match pattern /^[a-f0-9]{64}$/u", "invalid_format");
        if (MetadataDigest(body, "snapshot") is not { } snapshot)
            return InvalidField("snapshot", "Invalid string: must match pattern /^[a-f0-9]{64}$/u", "invalid_format");
        var coverOnly = false;
        if (body.TryGetProperty("intent", out var intent))
        {
            if (intent.ValueKind != JsonValueKind.String || intent.GetString() is not ("match" or "cover"))
                return InvalidField("intent", "Invalid option: expected one of \"match\"|\"cover\"", "invalid_value");
            coverOnly = intent.GetString() == "cover";
        }
        var artwork = await library.ApplyMatchAsync(EditableMountedRom(c, id), candidate, snapshot, coverOnly, c.RequestAborted);
        return Results.Json(new { artwork });
    }

    private static async Task<IResult> RetryMetadataArtworkAsync(HttpContext c, string id, MountedLibrary library)
    {
        var artwork = await library.RetryGameArtworkAsync(EditableMountedRom(c, id), c.RequestAborted);
        return Results.Json(new { artwork });
    }

    private static async Task<IResult> IdentifyMetadataAsync(HttpContext c, string id, MountedLibrary library)
    {
        var body = await MetadataBodyAsync(c);
        if (ValidateMetadataObject(body) is { } error) return error;
        long? launchboxId = null;
        string? libretroId = null, name = null;
        if (body.TryGetProperty("launchboxId", out var launchbox))
        {
            if (launchbox.ValueKind != JsonValueKind.Number || !launchbox.TryGetDecimal(out var number) ||
                number is <= 0 or > 9_007_199_254_740_991 || number != decimal.Truncate(number))
                return InvalidField("launchboxId", "Expected a positive integer");
            launchboxId = (long)number;
        }
        if (body.TryGetProperty("libretroId", out var libretro))
        {
            if (libretro.ValueKind != JsonValueKind.String || libretro.GetString() is not { Length: > 0 and <= 255 } value)
                return InvalidField("libretroId", "Expected a string of 1 to 255 characters");
            libretroId = value;
        }
        if (body.TryGetProperty("name", out var title))
        {
            if (title.ValueKind != JsonValueKind.String || title.GetString()?.Trim() is not { Length: > 0 and <= 255 } value)
                return InvalidField("name", "Expected a string of 1 to 255 characters");
            name = value;
        }
        var updated = await library.IdentifyRomAsync(EditableMountedRom(c, id, identify: true),
            new IdentificationRequest(launchboxId, libretroId, name), c.RequestAborted);
        var response = DisplayRom(c, updated);
        response.Remove("isFavorite");
        return Results.Json(response);
    }
}
