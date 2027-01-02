using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;

namespace EsWe.Service;

internal static partial class Api
{
    private static bool SupportsCorePreference(RomRow rom, string[] cores) =>
        cores.Length > 1 && (rom.MountedSource is null ||
            string.IsNullOrEmpty(PreferenceText(JsonNode.Parse(rom.MountedSource)?["unsupportedReason"])));

    private static string PlatformCore(HttpContext c, string platform, string[] cores)
    {
        var settings = RequestPreference(c)["emulator"]!["platform"] as JsonObject;
        var configured = PreferenceText((settings?[platform] as JsonObject)?["core"]);
        return configured is not null && cores.Contains(configured) ? configured : cores[0];
    }

    private static (string Core, JsonObject? GameCorePreference) RomCore(HttpContext c, RomRow rom)
    {
        var cores = Cores(rom.Platform);
        if (cores.Length == 0)
            throw new ApiError(422, "Emulator choice is not available for this game");
        var platformCore = PlatformCore(c, rom.Platform, cores);
        if (!SupportsCorePreference(rom, cores))
            return (platformCore, null);

        using var db = Open(c);
        var selected = db.QuerySingleOrDefault<string>("""
            SELECT core FROM rom_core_preferences
            WHERE user_id = @UserId AND rom_id = @RomId AND status = 1
            """, new { UserId = User(c).Id, RomId = rom.Id });
        if (!cores.Contains(selected))
            selected = null;
        return (selected ?? platformCore, new JsonObject { ["override"] = selected, ["platformCore"] = platformCore });
    }

    internal static JsonObject Playback(HttpContext c, RomRow rom)
    {
        var (core, gameCorePreference) = RomCore(c, rom);
        return new JsonObject
        {
            ["core"] = core,
            ["gameCorePreference"] = gameCorePreference,
            ["state"] = ResumeState(c, rom, core)
        };
    }

    private static async Task<IResult> UpdateRomCoreAsync(HttpContext c, string id)
    {
        if (!c.Request.HasJsonContentType())
            return InvalidField("core");
        var json = await ReadPreferenceBodyAsync(c);
        if (json is not JsonObject body)
        {
            var received = json?.GetValueKind() switch
            {
                JsonValueKind.Array => "array",
                JsonValueKind.String => "string",
                JsonValueKind.Number => "number",
                JsonValueKind.True or JsonValueKind.False => "boolean",
                _ => "null"
            };
            return InvalidFields([new
            {
                expected = "object", code = "invalid_type", path = Array.Empty<string>(),
                message = $"Invalid input: expected object, received {received}"
            }]);
        }
        if (!body.TryGetPropertyValue("core", out var value) ||
            (value is not null && (PreferenceText(value) is not { } name || !PlatformRegistry.CoreNames.Contains(name))))
            return InvalidField("core");

        var core = PreferenceText(value);
        var rom = RequireRom(c, id);
        var cores = Cores(rom.Platform);
        if (!SupportsCorePreference(rom, cores) || (core is not null && !cores.Contains(core)))
            throw new ApiError(422, "Emulator choice is not available for this game");

        var userId = User(c).Id;
        using var db = Open(c);
        if (core is null)
        {
            db.Execute("""
                UPDATE rom_core_preferences SET status = 0, updated_at = @Now
                WHERE user_id = @UserId AND rom_id = @RomId
                """, new { UserId = userId, RomId = rom.Id, Now = Now() });
        }
        else
        {
            db.Execute("""
                INSERT INTO rom_core_preferences (id, user_id, rom_id, core, created_at, updated_at)
                VALUES (@Id, @UserId, @RomId, @Core, @Now, @Now)
                ON CONFLICT(user_id, rom_id) DO UPDATE SET
                    core = excluded.core, status = 1, updated_at = excluded.updated_at
                """, new { Id = Id(), UserId = userId, RomId = rom.Id, Core = core, Now = Now() });
        }
        return Results.Json(new { core });
    }
}
