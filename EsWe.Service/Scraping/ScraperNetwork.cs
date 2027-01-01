using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Config = EsWe.Service.ScraperSettings.Config;

namespace EsWe.Service;

internal sealed partial class Scraper
{
    private const string ScreenRoot = "https://api.screenscraper.fr/api2/";
    private const string GamesRoot = "https://api.thegamesdb.net/";
    private const string ArtRoot = "https://cdn.thegamesdb.net/images/original/";
    private readonly SemaphoreSlim requests = new(1, 1);
    private readonly MemoryCache mediaCache = new(new MemoryCacheOptions { SizeLimit = 128 * 1024 * 1024 });
    private long nextScreenRequest;
    private long screenInterval;

    private static ApiError ProviderFailure() => new(502, "The scraper provider returned an invalid or unavailable response");
    private static ApiError ProviderLimit() => new(429, "The scraper provider request limit was reached", "scraper-quota");

    private static bool AllowedMedia(Uri url, string provider, string kind)
    {
        if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo != "" || url.Fragment != "")
            return false;
        if (provider == "thegamesdb")
            return url.Host == "cdn.thegamesdb.net" && url.Query == "" &&
                url.AbsolutePath.StartsWith("/images/original/boxart/front/", StringComparison.Ordinal);
        return provider == "screenscraper" && url.Host == "api.screenscraper.fr" && url.AbsolutePath == kind switch
        {
            "videos" => "/api2/mediaVideoJeu.php",
            "manuals" => "/api2/mediaManuelJeu.php",
            _ => "/api2/mediaJeu.php"
        };
    }

    private static async Task<byte[]> ReadAsync(HttpContent content, int limit, CancellationToken ct)
    {
        if (content.Headers.ContentLength is { } length)
        {
            if (length <= 0 || length > limit) throw ProviderFailure();
            var bytes = new byte[(int)length];
            await using var input = await content.ReadAsStreamAsync(ct);
            await input.ReadExactlyAsync(bytes, ct);
            return bytes;
        }
        // The decompressed stream may not have a Content-Length.
        await content.LoadIntoBufferAsync(limit, ct);
        return await content.ReadAsByteArrayAsync(ct);
    }

    private async Task<T> RequestAsync<T>(Config config, Uri url, int seconds,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        await requests.WaitAsync(ct);
        try
        {
            var screen = url.Host == "api.screenscraper.fr";
            var delay = nextScreenRequest - Environment.TickCount64;
            if (screen && delay > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(delay), ct);
            settings.RequireCurrent(config);
            library.CheckMetadataPolicy();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            using var http = library.Http.CreateClient("scraper");
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if ((int)response.StatusCode is 429 or 430 or 431) throw ProviderLimit();
            if ((int)response.StatusCode is 401 or 403 or 423 or 426)
                throw new ApiError(502, "The scraper provider denied access", "scraper-access");
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.NotFound)) throw ProviderFailure();
            var result = await read(response, timeout.Token);
            if (screen) nextScreenRequest = Environment.TickCount64 + screenInterval;
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not ApiError)
        {
            // Transport and parser errors can contain credentials, URLs and untrusted response text.
            throw ProviderFailure();
        }
        finally
        {
            requests.Release();
        }
    }

    private Task<JsonElement> ProviderJsonAsync(Config config, string endpoint, Dictionary<string, string?> query,
        CancellationToken ct)
    {
        var url = new Uri(QueryHelpers.AddQueryString(endpoint, query));
        return RequestAsync(config, url, 20, async (response, token) =>
        {
            if (response.StatusCode == HttpStatusCode.NotFound) return default(JsonElement);
            if (response.Content.Headers.ContentType?.MediaType is not ("application/json" or "text/json"))
                throw ProviderFailure();
            var json = JsonSerializer.Deserialize<JsonElement>(await ReadAsync(response.Content, 4 * 1024 * 1024, token));
            if (json.ValueKind != JsonValueKind.Object) throw ProviderFailure();
            if (url.Host == "api.screenscraper.fr")
            {
                var user = Field(Field(json, "response"), "ssuser");
                if (Integer(Field(user, "maxrequestspermin")) is > 0 and var rate)
                    screenInterval = (long)Math.Ceiling(60_000d / rate);
                if (Integer(Field(user, "maxrequestsperday")) is > 0 and var daily && Integer(Field(user, "requeststoday")) >= daily ||
                    Integer(Field(user, "maxrequestskoperday")) is > 0 and var misses && Integer(Field(user, "requestskotoday")) >= misses)
                    throw ProviderLimit();
            }
            else if (Integer(Field(json, "code")) is not (0 or 200)) throw ProviderFailure();
            return json;
        }, ct);
    }

    private async Task<EsdeAsset> DownloadAsync(Config config, string provider, RemoteAsset remote, bool preview,
        CancellationToken ct)
    {
        library.CheckMetadataPolicy();
        settings.RequireCurrent(config);
        if (!AllowedMedia(remote.Url, provider, remote.Kind)) throw ProviderFailure();
        if (mediaCache.TryGetValue(remote.Id, out EsdeAsset? cached) && cached != null) return cached;
        return await RequestAsync(config, remote.Url, remote.Kind == "videos" ? 90 : 30, async (response, token) =>
        {
            if (response.StatusCode != HttpStatusCode.OK) throw ProviderFailure();
            var extension = response.Content.Headers.ContentType?.MediaType switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                "video/mp4" => ".mp4",
                "video/webm" => ".webm",
                "application/pdf" => ".pdf",
                _ => throw ProviderFailure()
            };
            if (EsdeIndex.MediaType(remote.Kind, extension) == null) throw ProviderFailure();
            var bytes = await ReadAsync(response.Content, EsdeAsset.MaxBytes(remote.Kind), token);
            var asset = new EsdeAsset(remote.Kind, extension, bytes);
            if (!asset.IsValid()) throw ProviderFailure();
            if (preview)
                mediaCache.Set(remote.Id, asset, new MemoryCacheEntryOptions()
                    .SetSize(bytes.Length).SetAbsoluteExpiration(TimeSpan.FromMinutes(2)));
            return asset;
        }, ct);
    }
}
