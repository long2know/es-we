using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;

namespace EsWe.Service;

internal static partial class Api
{
    private sealed record ScraperSearch(string RomId, string Provider, string? Query = null);
    private sealed record ScraperApply(string RomId, string Snapshot, string CandidateId, string[] Assets, string[]? Overwrite = null);
    private sealed record ScraperBatch(string Provider, bool MissingOnly, string[] Assets, string[]? Overwrite = null, string? System = null);
    private static readonly JsonSerializerOptions ScraperJson = new(JsonSerializerOptions.Web)
    {
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static void MapScraper(RouteGroupBuilder mounted)
    {
        var scraper = mounted.MapGroup("/scraper").AddEndpointFilter(async (context, next) =>
        {
            var c = context.HttpContext;
            if (!IsAdmin(c)) throw new ApiError(403, "Forbidden");
            c.Response.Headers.CacheControl = "private, no-store";
            return await next(context);
        });
        scraper.MapGet("/settings", (Scraper service) => Results.Json(service.Settings()));
        scraper.MapPatch("/settings", UpdateScraperSettingsAsync);
        scraper.MapGet("/jobs/{id}/events", (HttpContext c, string id, Scraper service) =>
            service.EventsAsync(c, User(c).Id, id));
        var online = scraper.MapGroup("").AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.RequestServices.GetRequiredService<MountedLibrary>().CheckMetadataPolicy();
            return await next(context);
        });
        online.MapPost("/search", ScraperSearchAsync);
        online.MapGet("/preview/{id}", ScraperPreviewAsync);
        online.MapPost("/apply", ScraperApplyAsync);
        online.MapPost("/jobs", ScraperBatchAsync);
    }

    private static async Task<T> ScraperBodyAsync<T>(HttpContext c) where T : class
    {
        if (!c.Request.HasJsonContentType()) throw new ApiError(400, "Expected a JSON request");
        if (c.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
            limit.MaxRequestBodySize = 32 * 1024;
        return await JsonSerializer.DeserializeAsync<T>(c.Request.Body, ScraperJson, c.RequestAborted)
            ?? throw new ApiError(400, "Expected a JSON object");
    }

    private static async Task<IResult> UpdateScraperSettingsAsync(HttpContext c, Scraper service)
    {
        var changes = await ScraperBodyAsync<Dictionary<string, string>>(c);
        if (changes.Count == 0 || !changes.All(ScraperSettings.Valid)) return InvalidField(null);
        return Results.Json(service.Settings(changes));
    }

    private static bool ScrapeRomId(string id) => id.Length is > 0 and <= 128 &&
        id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_');

    private static async Task<IResult> ScraperSearchAsync(HttpContext c, Scraper service)
    {
        var body = await ScraperBodyAsync<ScraperSearch>(c);
        if (!ScraperSettings.ValidProvider(body.Provider)) return InvalidField("provider");
        if (!ScrapeRomId(body.RomId)) return InvalidField("romId");
        var query = body.Query?.Trim();
        if (query != null && (query.Length > 120 || query.Any(char.IsControl) || query.Contains("://") ||
            query.StartsWith('/') || query.Contains('\\') || query.Contains("../")))
            return InvalidField("query");
        return Results.Json(await service.SearchAsync(User(c).Id, body.RomId, body.Provider, query, c.RequestAborted));
    }

    private static async Task<IResult> ScraperPreviewAsync(HttpContext c, string id, Scraper service)
    {
        var asset = await service.PreviewAsync(User(c).Id, id, c.RequestAborted);
        var revision = Convert.ToHexStringLower(SHA256.HashData(asset.Content));
        return FileResponse(c, new MemoryStream(asset.Content, writable: false), revision, FileMime("preview" + asset.Extension));
    }

    private static ScrapeSelection? Selection(string[] assets, string[]? overwrite, bool missingOnly = false)
    {
        overwrite ??= [];
        if (assets.Length is 0 or > 8 || assets.Distinct().Count() != assets.Length ||
            assets.Any(asset => asset is not ("metadata" or "covers" or "3dboxes" or "miximages" or "screenshots" or "videos" or "manuals" or "marquees")) ||
            overwrite.Distinct().Count() != overwrite.Length || overwrite.Except(assets).Any())
            return null;
        return new(assets, missingOnly ? new HashSet<string>() : overwrite.ToHashSet());
    }

    private static async Task<IResult> ScraperApplyAsync(HttpContext c, Scraper service)
    {
        var body = await ScraperBodyAsync<ScraperApply>(c);
        if (!ScrapeRomId(body.RomId)) return InvalidField("romId");
        if (body.Snapshot.Length != 64 || !body.Snapshot.All(char.IsAsciiHexDigitLower)) return InvalidField("snapshot");
        if (body.CandidateId.Length != 64 || !body.CandidateId.All(char.IsAsciiHexDigitLower)) return InvalidField("candidateId");
        if (Selection(body.Assets, body.Overwrite) is not { } selection) return InvalidField("assets");
        return Results.Json(await service.ApplyAsync(User(c).Id, body.RomId, body.Snapshot, body.CandidateId,
            selection, c.RequestAborted));
    }

    private static async Task<IResult> ScraperBatchAsync(HttpContext c, Scraper service)
    {
        var body = await ScraperBodyAsync<ScraperBatch>(c);
        if (!ScraperSettings.ValidProvider(body.Provider)) return InvalidField("provider");
        if (Selection(body.Assets, body.Overwrite, body.MissingOnly) is not { } selection) return InvalidField("assets");
        var jobId = service.StartJob(User(c).Id, body.Provider, body.System, selection);
        return Results.Json(new { jobId }, statusCode: StatusCodes.Status202Accepted);
    }
}
