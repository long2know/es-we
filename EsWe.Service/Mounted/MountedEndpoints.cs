using System.Text.Json;

namespace EsWe.Service;

internal static partial class Api
{
    internal static void MapMountedLibrary(RouteGroupBuilder api)
    {
        var mounted = api.MapGroup("/mounted-library");
        MapEsdeOverlay(mounted);
        MapScraper(mounted);
        mounted.MapGet("", (MountedLibrary library) => Results.Json(library.Status()));
        mounted.MapPost("", async (HttpContext c, MountedLibrary library) =>
        {
            RequireMountedAdmin(c);
            return Results.Json(await library.RescanAsync());
        });
        mounted.MapPost("/cancel", async (HttpContext c, MountedLibrary library) =>
        {
            RequireMountedAdmin(c);
            return Results.Json(await library.CancelScanAsync());
        });
        mounted.MapPatch("", UpdateMountedSettings);
        mounted.MapGet("/hidden", (HttpContext c, MountedLibrary library) =>
        {
            RequireMountedAdmin(c);
            c.Response.Headers.CacheControl = "private, no-store";
            return Results.Json(library.HiddenGames());
        });
        mounted.MapPost("/hidden/{id}/restore", (HttpContext c, string id, MountedLibrary library) =>
        {
            RequireMountedAdmin(c);
            library.RestoreHidden(id);
            return Results.Json(new { id });
        });
    }

    private static void RequireMountedAdmin(HttpContext c)
    {
        if (!IsAdmin(c)) throw new ApiError(403, "Forbidden");
    }

    private static async Task<IResult> UpdateMountedSettings(HttpContext c, MountedLibrary library)
    {
        if (!c.Request.HasJsonContentType()) return InvalidField(null);
        using var body = await JsonDocument.ParseAsync(c.Request.Body, cancellationToken: c.RequestAborted);
        if (body.RootElement.ValueKind != JsonValueKind.Object)
            return InvalidField(null, "Invalid input: expected object", "invalid_type");
        if (body.RootElement.TryGetProperty("scanIntervalSeconds", out _)) RequireMountedAdmin(c);
        bool? automatic = null;
        int? interval = null;
        var extra = new List<string>();
        foreach (var field in body.RootElement.EnumerateObject())
        {
            switch (field.Name)
            {
                case "automaticMetadata":
                    if (field.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return InvalidField(field.Name, "Invalid input: expected boolean", "invalid_type");
                    automatic = field.Value.GetBoolean();
                    break;
                case "scanIntervalSeconds":
                    if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetDouble(out var value) ||
                        !double.IsInteger(value))
                        return InvalidField(field.Name, "Invalid input: expected integer", "invalid_type");
                    if (value < 0) return InvalidField(field.Name, "Too small: expected number to be >=0", "too_small");
                    if (value > 86400) return InvalidField(field.Name, "Too big: expected number to be <=86400", "too_big");
                    interval = (int)value;
                    break;
                default:
                    extra.Add(field.Name);
                    break;
            }
        }
        if (extra.Count > 0)
            return InvalidFields([new { code = "unrecognized_keys", keys = extra, path = Array.Empty<string>(), message = "Unrecognized keys" }]);
        if (automatic == null && interval == null) return InvalidField(null);
        return Results.Json(library.UpdateSettings(automatic, interval));
    }
}
