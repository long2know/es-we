using System.Globalization;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.AspNetCore.Http.Features;

namespace EsWe.Service;

internal static partial class Api
{
    internal static void MapFiles(RouteGroupBuilder api)
    {
        string[] methods = [HttpMethods.Get, HttpMethods.Head];
        api.MapMethods("/files/{**id}", methods, GetLibraryFile);
        api.MapMethods("/roms/{id}/content", methods, GetRomContent);
        api.MapMethods("/roms/{id}/discs/{disc}", methods, GetPlaylistDisc);
        api.MapMethods("/mounted-library/gamelists/{system}/gamelist.xml", methods, GetEsdeGamelist);
    }

    private static bool SafeFileRequest(HttpContext c)
    {
        // Kestrel normalizes dot segments and decodes escapes except encoded slashes.
        // Check the original path too, so %252F cannot become a second spelling of '/'.
        var raw = c.Features.Get<IHttpRequestFeature>()?.RawTarget?.Split('?', 2)[0];
        return raw == null || !raw.Contains("%25", StringComparison.Ordinal) &&
            !Uri.UnescapeDataString(raw).Split('/').Any(part => part is "." or "..");
    }

    private static IResult GetLibraryFile(HttpContext c, string? id)
    {
        User(c);
        var fileId = id?.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
        if (fileId == null || !Storage.ValidId(fileId) || !SafeFileRequest(c))
            throw new ApiError(404, "File not found");

        var parts = fileId.Split('/');
        var options = Options(c);
        if (parts[0] == "mounted" && !options.EnableSharedRomLibrary)
            throw new ApiError(404, "File not found");

        // Sidecars are authorized by the published index and its current, visible ROM.
        if (parts is ["mounted", "esde", _])
        {
            try
            {
                return StreamFileId(c, fileId);
            }
            catch (ApiError ex) when (ex.Status == 404)
            {
                throw new ApiError(404, "File not found");
            }
        }
        if (!CanReadFile(c, fileId, parts))
            throw new ApiError(404, "File not found");

        if (parts[0] is not ("states" or "mounted") && options.StorageHost != "")
        {
            if (!Uri.TryCreate(options.StorageHost, UriKind.Absolute, out var host) ||
                host.Scheme is not ("https" or "http") || host.UserInfo != "")
                throw new ApiError(503, "Storage host unavailable");
            return Results.Redirect(new Uri(host, string.Join('/', parts.Select(Uri.EscapeDataString))).AbsoluteUri);
        }
        return StreamFileId(c, fileId);
    }

    private static bool CanReadFile(HttpContext c, string fileId, string[] parts)
    {
        if (parts is ["bioses", _, ..] or ["mounted", "bios", _])
            return Preference(c)["emulator"]?["platform"] is JsonObject platforms &&
                platforms.Any(p => p.Value is JsonObject platform && platform["bioses"] is JsonArray bioses &&
                    bioses.OfType<JsonObject>().Any(bios => bios["fileId"] is JsonValue value &&
                        value.TryGetValue<string>(out var id) && id == fileId));

        using var db = Open(c);
        if (parts is ["states", _, ..])
            return db.ExecuteScalar<int>("""
                SELECT 1 FROM states WHERE user_id = @UserId AND status = 1
                    AND (file_id = @FileId OR thumbnail_file_id = @FileId) LIMIT 1
                """, new { UserId = User(c).Id, FileId = fileId }) == 1;

        if (parts is ["roms", _, ..] or ["mounted", "roms", _])
            return db.ExecuteScalar<int>($"SELECT 1 FROM roms r WHERE {Visible(c)} AND r.file_id = @FileId LIMIT 1",
                new { OwnerId = OwnerId(c), FileId = fileId }) == 1;

        var romId = parts switch
        {
            ["attachments", _, _, var id, _, ..] => id,
            ["metadata", var id, _, ..] => id,
            _ => null
        };
        return romId != null && !fileId.Contains(',') && db.ExecuteScalar<int>($"""
            SELECT 1 FROM roms r WHERE {Visible(c)} AND r.id = @RomId AND (
                instr(',' || coalesce(r.game_boxart_file_ids, '') || ',', @Token) > 0 OR
                instr(',' || coalesce(r.game_thumbnail_file_ids, '') || ',', @Token) > 0)
            """, new { OwnerId = OwnerId(c), RomId = romId, Token = $",{fileId}," }) == 1;
    }

    private static IResult GetRomContent(HttpContext c, string id)
    {
        var rom = RequireRom(c, id);
        var prefix = rom.MountedSource == null ? "roms/" : "mounted/roms/";
        if (!rom.FileId.StartsWith(prefix, StringComparison.Ordinal) || !Storage.ValidId(rom.FileId))
            throw new ApiError(404, "File not found");
        return StreamFileId(c, rom.FileId);
    }

    private static IResult StreamFileId(HttpContext c, string fileId)
    {
        if (fileId.StartsWith("mounted/", StringComparison.Ordinal))
            return StreamMountedFile(c, c.RequestServices.GetRequiredService<MountedLibrary>().Resolve(fileId));

        try
        {
            var (stream, revision) = Storage.OpenRead(Options(c), fileId);
            return FileResponse(c, stream, revision, FileMime(fileId));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ApiError { Status: 400 })
        {
            throw new ApiError(404, "File not found");
        }
    }

    private static IResult GetPlaylistDisc(HttpContext c, string id, string disc)
    {
        User(c);
        if (disc.Length > 2 || !int.TryParse(disc, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            index < 1 || disc != index.ToString(CultureInfo.InvariantCulture))
            return InvalidField("disc", @"Invalid string: must match pattern /^[1-9]\d?$/u", "invalid_format");
        if (index > 20)
            return InvalidField("disc", "Too big: expected number to be <=20", "too_big");
        var revision = c.Request.Query["revision"].ToString();
        if (!c.Request.Query.ContainsKey("revision"))
            return InvalidField("revision", "Invalid input: expected string, received undefined", "invalid_type");
        if (revision.Length != 64 || !revision.All(char.IsAsciiHexDigitLower))
            return InvalidField("revision", "Invalid string: must match pattern /^[a-f0-9]{64}$/u", "invalid_format");

        var rom = RequireRom(c, id);
        if (!Options(c).EnableSharedRomLibrary || rom.MountedSource == null ||
            JsonNode.Parse(rom.MountedSource)?["playlist"] is not JsonObject ||
            rom.Platform is not ("psx" or "amiga" or "amiga600" or "amiga1200" or "amigacd32"))
            throw new ApiError(404, "Mounted playlist not found");
        if (rom.Platform == "psx" && index > 8)
            throw new ApiError(400, "Disc number exceeds the platform limit");

        var file = c.RequestServices.GetRequiredService<MountedLibrary>().Disc(rom.Id, index, revision);
        var extension = Path.GetExtension(file.Path);
        if (rom.Platform != "psx" && extension.ToLowerInvariant() is not (".adf" or ".adz" or ".dms" or ".zip"))
            throw new ApiError(404, "Mounted playlist disc not found");
        return StreamMountedFile(c, file, rom.Platform == "psx" ? null : $"disc-{disc}{extension}");
    }

    private static IResult GetEsdeGamelist(HttpContext c, string system)
    {
        User(c);
        if (!Options(c).EnableSharedRomLibrary || !SafeFileRequest(c) || !Storage.ValidId(system) || system.Contains('/'))
            throw new ApiError(404, "Mounted gamelist not found");
        var file = c.RequestServices.GetRequiredService<MountedLibrary>().Gamelist(system);
        if (file.Content == null)
            throw new ApiError(404, "Mounted gamelist not found");
        return StreamMountedFile(c, file, "gamelist.xml");
    }
}
