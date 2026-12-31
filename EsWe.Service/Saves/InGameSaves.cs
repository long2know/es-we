using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;

namespace EsWe.Service;

internal static partial class Api
{
    private const string CartridgeCore = "fceumm";
    private const string CartridgeAccountHeader = "x-retroassembly-account";
    private const int CartridgeSaveSize = 8 * 1024;
    private const int EncodedSaveSize = (CartridgeSaveSize + 2) / 3 * 4;
    private const int MaxCartridgeSize = 16 + 32 * (16 + 8) * 1024;

    private static ApiError ChangedSaveRom() => new(409, "The game changed; exit and start again");
    private static ApiError UnsupportedCartridge() => new(422, "In-game save sync is not supported for this cartridge");

    private static async Task<IResult> InGameSaveAsync(HttpContext c, string id)
    {
        c.Response.Headers.CacheControl = "private, no-store";
        if (id.Length is < 1 or > 128 || id.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '-')))
            return InvalidField("id");
        var query = c.Request.Query;
        foreach (var (key, value) in query)
            if (key is not ("core" or "romDigest" or "revision") || value.Count != 1)
                return InvalidField(key);
        if (query["core"].ToString() != CartridgeCore)
            return InvalidField("core");
        var revision = query.TryGetValue("revision", out var input) ? input.ToString() : null;
        if (revision is not null && !ValidSaveRevision(revision))
            return InvalidField("revision");
        var digest = query["romDigest"].ToString();
        if (!ValidSaveRevision(digest))
            return InvalidField("romDigest");
        if (c.Request.Headers[CartridgeAccountHeader] is not [string account] || account.Length is < 1 or > 128)
            return InvalidField(CartridgeAccountHeader);

        string? data = null, version = null;
        if (HttpMethods.IsPut(c.Request.Method))
        {
            var body = await ReadCartridgeSaveAsync(c);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("data", out var payload)
                || payload.ValueKind != JsonValueKind.String || payload.GetString() is not string encoded
                || !ValidCartridgeSave(encoded))
                return InvalidField("data");
            data = encoded;
            if (!body.TryGetProperty("version", out var current))
                return InvalidField("version");
            if (current.ValueKind != JsonValueKind.Null)
            {
                if (current.ValueKind != JsonValueKind.String || current.GetString() is not { Length: 36 } token
                    || !Guid.TryParseExact(token, "D", out var parsed) || parsed.Version != 4 || parsed.Variant is < 8 or > 11)
                    return InvalidField("version");
                version = token;
            }
            foreach (var property in body.EnumerateObject())
                if (property.Name is not ("data" or "version"))
                    return InvalidField(property.Name);
        }

        var rom = RequireRom(c, id);
        var userId = User(c).Id;
        if (userId != account)
            throw new ApiError(409, "Signed-in account changed; exit and start again");
        var source = rom.MountedSource is null ? null : JsonNode.Parse(rom.MountedSource);
        if (rom.Platform is not ("nes" or "famicom") || !rom.FileName.EndsWith(".nes", StringComparison.OrdinalIgnoreCase)
            || source?["playlist"] is not null || source?["unsupportedReason"] is not null)
            throw UnsupportedCartridge();
        if (RomCore(c, rom).Core != CartridgeCore || revision != source?["revision"]?.GetValue<string>())
            throw ChangedSaveRom();
        await CheckCartridgeAsync(c, rom.FileId, revision, digest);

        var currentRom = $"""
            {CurrentSaveRom(c)}
            AND json_extract(r.mounted_source, '$.playlist') IS NULL
            AND json_extract(r.mounted_source, '$.unsupportedReason') IS NULL
            """;
        const string forSource = "s.user_id = @UserId AND s.rom_id = @RomId AND s.core = @Core AND s.source = @Source";
        var args = new
        {
            UserId = userId,
            OwnerId = OwnerId(c),
            RomId = rom.Id,
            RomFileId = rom.FileId,
            rom.FileName,
            rom.Platform,
            Revision = revision,
            Core = CartridgeCore,
            Source = revision is null ? digest : $"{revision}:{digest}",
            Data = data,
            Version = version,
            NewVersion = data is null ? null : Guid.NewGuid().ToString()
        };
        using var db = Open(c);
        if (data is null)
        {
            var save = db.QuerySingleOrDefault<InGameSaveRow>($"""
                SELECT s.data, s.version FROM roms r LEFT JOIN in_game_saves s ON {forSource}
                WHERE {currentRom}
                """, args) ?? throw ChangedSaveRom();
            return Results.Json(new { data = save.Data, version = save.Version });
        }

        // A null version means create-only. A stale tab must never overwrite a newer save.
        var write = version is null ? $"""
            INSERT INTO in_game_saves (user_id, rom_id, core, source, data, version)
            SELECT @UserId, r.id, @Core, @Source, @Data, @NewVersion FROM roms r WHERE {currentRom}
            ON CONFLICT DO NOTHING
            """ : $"""
            UPDATE in_game_saves AS s SET data = @Data, version = @NewVersion
            WHERE {forSource} AND s.version = @Version AND EXISTS (SELECT 1 FROM roms r WHERE {currentRom})
            """;
        // Avoid an autocommit RETURNING reader: SQLite may need to wait for concurrent readers at commit.
        if (db.Execute(write, args) != 1)
            throw new ApiError(409, "In-game save changed; exit and start again before syncing");
        return Results.Json(new { version = args.NewVersion });
    }

    private static async Task<JsonElement> ReadCartridgeSaveAsync(HttpContext c)
    {
        const int maxBytes = EncodedSaveSize + 256;
        if (c.Request.ContentLength > maxBytes)
            throw new ApiError(413, "In-game save payload too large");
        var buffer = new byte[maxBytes + 1];
        var read = await c.Request.Body.ReadAtLeastAsync(buffer, buffer.Length, false, c.RequestAborted);
        if (read > maxBytes)
            throw new ApiError(413, "In-game save payload too large");
        if (!c.Request.HasJsonContentType())
            return default;
        return JsonElement.Parse(buffer.AsSpan(0, read), new JsonDocumentOptions { AllowDuplicateProperties = false });
    }

    private static bool ValidCartridgeSave(string data)
    {
        if (data.Length != EncodedSaveSize)
            return false;
        var bytes = new byte[CartridgeSaveSize];
        return Convert.TryFromBase64String(data, bytes, out var size) && size == CartridgeSaveSize
            && Convert.ToBase64String(bytes) == data;
    }

    private static FileStream OpenCartridge(HttpContext c, string fileId, string? revision)
    {
        var prefix = revision is null ? "roms/" : "mounted/roms/";
        if (!fileId.StartsWith(prefix, StringComparison.Ordinal) || !Storage.ValidId(fileId))
            throw new ApiError(404, "ROM file not found");
        if (revision is null)
            return Storage.OpenRead(Options(c), fileId).Stream;

        var mounted = c.RequestServices.GetRequiredService<MountedLibrary>().Resolve(fileId);
        if (revision != mounted.Revision)
            throw ChangedSaveRom();
        return mounted.OpenRead();
    }

    private static async Task CheckCartridgeAsync(HttpContext c, string fileId, string? revision, string digest)
    {
        try
        {
            await using var stream = OpenCartridge(c, fileId, revision);
            var length = stream.Length;
            if (length is < 16 or > MaxCartridgeSize)
                throw UnsupportedCartridge();

            var buffer = new byte[length + 1];
            var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, c.RequestAborted);
            if (read != length)
                throw ChangedSaveRom();
            var rom = buffer.AsSpan(0, read);
            if (!SupportsCartridgeSave(rom))
                throw UnsupportedCartridge();
            if (Convert.ToHexStringLower(SHA256.HashData(rom)) != digest)
                throw ChangedSaveRom();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ApiError(404, "ROM file not found");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ApiError(503, "ROM file unavailable");
        }
    }

    // FCEUmm sync supports only full, battery-backed MMC1 iNES images without a trainer.
    private static bool SupportsCartridgeSave(ReadOnlySpan<byte> rom) =>
        rom.StartsWith("NES\x1a"u8) && rom[4] is >= 1 and <= 32 && rom[5] <= 32
        && rom[6] is 0x12 or 0x13 && rom[7] == 0 && rom[8] <= 1 && rom[9] <= 1
        && !rom[10..16].ContainsAnyExcept((byte)0)
        && rom.Length == 16 + (rom[4] * 16 + rom[5] * 8) * 1024;
}
