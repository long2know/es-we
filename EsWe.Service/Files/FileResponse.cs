using Microsoft.Net.Http.Headers;

namespace EsWe.Service;

internal static partial class Api
{
    private static string FileMime(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".avi" => "video/x-msvideo",
        ".gif" => "image/gif",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".mkv" => "video/x-matroska",
        ".mov" => "video/quicktime",
        ".mp4" => "video/mp4",
        ".ogv" => "video/ogg",
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".svg" => "image/svg+xml",
        ".webm" => "video/webm",
        ".webp" => "image/webp",
        ".xml" => "application/xml",
        _ => "application/octet-stream"
    };

    private static IResult StreamMountedFile(HttpContext c, MountedFile file, string? inlineName = null)
    {
        Stream stream = file.Content == null ? file.OpenRead() : new MemoryStream(file.Content, writable: false);
        return FileResponse(c, stream, file.Revision, file.ContentType ?? FileMime(file.Path), inlineName);
    }

    private static IResult FileResponse(HttpContext c, Stream stream, string revision, string contentType,
        string? inlineName = null)
    {
        try
        {
            DateTimeOffset? modified = stream is FileStream file ? File.GetLastWriteTimeUtc(file.SafeFileHandle) : null;
            var tag = new EntityTagHeaderValue($"\"{revision}\"");
            NormalizeFileRange(c.Request.Headers, stream.Length, modified);
            var headers = c.Response.Headers;
            headers.CacheControl = "private, no-store";
            headers["X-Content-Type-Options"] = "nosniff";
            headers["Cross-Origin-Resource-Policy"] = "same-origin";
            if (contentType is "image/svg+xml" or "application/xml")
                headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
            if (inlineName != null)
                headers.ContentDisposition = $"inline; filename=\"{inlineName}\"";

            // ASP.NET owns the opened handle through GET, HEAD, preconditions and aborted transfers.
            return Results.File(stream, contentType, lastModified: modified, entityTag: tag, enableRangeProcessing: true);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static void NormalizeFileRange(IHeaderDictionary headers, long size, DateTimeOffset? modified)
    {
        if (headers.Range.Count == 0)
            return;
        var range = headers.Range.ToString();
        if (!range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase) ||
            headers.IfRange.Count > 0 && (!RangeConditionHeaderValue.TryParse(headers.IfRange.ToString(), out var condition)
                || condition.LastModified.HasValue && !modified.HasValue))
        {
            headers.Remove(HeaderNames.Range);
            return;
        }

        // The original single-range contract rejects malformed and multipart byte ranges.
        // Let the framework emit 416, but only after it evaluates the other preconditions.
        if (range.AsSpan("bytes=".Length).ContainsAnyExcept("0123456789-") ||
            !RangeHeaderValue.TryParse(range, out var parsed) || parsed.Ranges.Count != 1)
            headers.Range = FormattableString.Invariant($"bytes={size}-");
    }
}
