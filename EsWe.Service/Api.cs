using System.Globalization;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal sealed class ApiError(int status, string message, string? code = null) : Exception(message)
{
    internal int Status { get; } = status;
    internal string? Code { get; } = code;
}

internal sealed record UserInfo(string Id, string Username, int LibraryMode);

internal static partial class Api
{
    private static readonly object ManagedOwnerKey = new();
    private static readonly JsonSerializerOptions ValidationFormat = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    internal static EsWeOptions Options(HttpContext c) => c.RequestServices.GetRequiredService<EsWeOptions>();
    internal static SqliteConnection Open(HttpContext c) => c.RequestServices.GetRequiredService<LibraryDb>().Open();
    internal static string Id() => RandomNumberGenerator.GetString("346789ABCDEFGHJKLMNPQRTUVWXYabcdefghijkmnpqrtwxyz", 10);
    internal static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    internal static IResult JsonNull() => Results.Text("null", "application/json");

    internal static IResult InvalidField(string? field, string message = "Invalid input", string code = "custom") =>
        InvalidFields([new { code, path = field == null ? Array.Empty<string>() : [field], message }]);

    internal static IResult InvalidFields(IEnumerable<object> issues) => Results.Json(new
    {
        success = false,
        error = new { name = "ZodError", message = JsonSerializer.Serialize(issues, ValidationFormat) }
    }, statusCode: 400);

    internal static UserInfo? Current(HttpContext c) => c.Items[typeof(UserInfo)] as UserInfo;
    internal static UserInfo User(HttpContext c) => Current(c) ?? throw new ApiError(401, "Authentication required");

    private static string? ManagedOwnerId(HttpContext c)
    {
        if (c.Items.TryGetValue(ManagedOwnerKey, out var cached))
            return cached as string;

        using var db = Open(c);
        var owner = db.QueryFirstOrDefault<string>(
            $"SELECT id FROM users WHERE {ManagedUsers} ORDER BY created_at, rowid LIMIT 1", new { AuthentikIssuer });
        c.Items[ManagedOwnerKey] = owner;
        return owner;
    }

    internal static string OwnerId(HttpContext c)
    {
        var user = User(c);
        return user.LibraryMode == 1 ? ManagedOwnerId(c) ?? user.Id : user.Id;
    }

    internal static bool IsAdmin(HttpContext c) =>
        Current(c) is { } user && (EffectiveAuthMode(c) == "authentik" ? AuthentikAdmin(c) : user.Id == ManagedOwnerId(c));

    internal static void RequireCollection(HttpContext c, string collectionId)
    {
        using var db = Open(c);
        RequireCollection(db, CollectionUserId(c), collectionId);
    }

    internal static string Visible(HttpContext c, string alias = "r")
    {
        var options = Options(c);
        var r = alias.Length == 0 ? "" : alias + ".";
        var owned = $"{r}user_id = @OwnerId";
        var mounted = $"({r}user_id IS NULL AND json_extract({r}mounted_source, '$.available') = 1)";
        var access = !options.EnableSharedRomLibrary ? owned
            : options.SharedLibraryOnly ? mounted : $"({owned} OR {mounted})";
        return $"({r}status = 1 AND {access})";
    }

    // Playlist members stay accessible by ID, in favorites and in private history.
    internal static string Ungrouped(string alias = "r")
    {
        var r = alias.Length == 0 ? "roms" : alias;
        return $"""
            (json_extract({r}.mounted_source, '$.groupedBy') IS NULL OR NOT EXISTS (
                SELECT 1 FROM roms parent
                WHERE parent.file_id = json_extract({r}.mounted_source, '$.groupedBy')
                    AND parent.user_id IS NULL AND parent.status = 1
                    AND json_extract(parent.mounted_source, '$.available') = 1
            ))
            """;
    }

    internal static RomRow RequireRom(HttpContext c, string id, bool editable = false)
    {
        var owner = OwnerId(c);
        using var db = Open(c);
        var rom = db.QuerySingleOrDefault<RomRow>($"SELECT r.* FROM roms r WHERE r.id = @Id AND {Visible(c)}",
            new { Id = id, OwnerId = owner }) ?? throw new ApiError(404, "ROM not found");
        if (editable && rom.MountedSource is null && User(c).LibraryMode == 1)
            throw new ApiError(403, "You are using a shared library and cannot modify its contents.");
        return rom;
    }

    internal static RomRow ResolvePageRom(HttpContext c, string platform, string fileName, string? id, out string? redirect)
    {
        RomRow rom;
        if (!string.IsNullOrEmpty(id))
            rom = RequireRom(c, id);
        else
        {
            using var db = Open(c);
            rom = db.QueryFirstOrDefault<RomRow>($"""
                SELECT r.* FROM roms r WHERE r.platform = @Platform AND r.file_name = @FileName
                    AND {Visible(c)} LIMIT 1
                """, new { Platform = platform, FileName = fileName, OwnerId = OwnerId(c) })
                ?? throw new ApiError(404, "ROM not found");
        }

        if (rom.FileName != fileName || !KnownPlatform(rom.Platform) ||
            (!UploadPlatform(rom.Platform) && !Options(c).EnableSharedRomLibrary))
            throw new ApiError(404, "ROM not found");
        redirect = !string.IsNullOrEmpty(id) && rom.MountedSource != null &&
            (platform == "amiga" && PlatformRegistry.All[rom.Platform].AmigaVariant ||
             platform == "pcengine" && MountedLibrary.LegacyPcEngineAlias(rom.Platform) &&
             string.Equals(JsonNode.Parse(rom.MountedSource)?["path"]?.GetValue<string>().Split('/', 2)[0],
                 rom.Platform, StringComparison.OrdinalIgnoreCase))
            ? LegacyPlatformPath(c, rom) : null;
        if (rom.Platform != platform && redirect == null)
            throw new ApiError(404, "ROM not found");
        return rom;
    }

    internal static JsonObject Wire(object row)
    {
        var fields = row as IEnumerable<KeyValuePair<string, object?>>
            ?? JsonSerializerOptions.Web.GetTypeInfo(row.GetType()).Properties
                .Select(property => KeyValuePair.Create(property.Name, property.Get?.Invoke(row)));
        var result = new JsonObject();
        foreach (var (key, value) in fields)
        {
            var name = WireName(key);
            if (name is "password" or "passwordHash" or "newPassword")
                continue;

            result[name] = value switch
            {
                null or DBNull => null,
                string json when name is "rawGameMetadata" or "mountedSource" or "playlist" or "emulator" or
                    "input" or "ui" or "user" => string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json),
                long or int when name is "createdAt" or "updatedAt" or "expiresAt" or "lastActivityAt" or
                    "lastLaunched" or "gameReleaseDate" => DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(value))
                        .ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
                long or int when name is "isSuper" or "automaticMetadata" => Convert.ToBoolean(value),
                _ => JsonSerializer.SerializeToNode(value, JsonSerializerOptions.Web)
            };
        }
        return result;
    }

    private static string WireName(string name)
    {
        if (!name.Contains('_'))
            return JsonNamingPolicy.CamelCase.ConvertName(name);

        var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts[0] + string.Concat(parts.Skip(1).Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
    }
}
