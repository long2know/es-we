using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal static partial class Api
{
    private static readonly object PreferenceCacheKey = new();

    internal static void MapPreference(RouteGroupBuilder api)
    {
        var routes = api.MapGroup("/preference");
        routes.MapGet("", (HttpContext c) => Results.Json(Preference(c)));
        routes.MapPost("", async (HttpContext c) =>
        {
            var patch = await ReadPreferenceBodyAsync(c) as JsonObject ?? throw new ApiError(400, "Expected a JSON object");
            return Results.Json(UpdatePreference(c, patch));
        });
        routes.MapPut("/roms/{id}/core", UpdateRomCoreAsync);
        routes.MapPost("/bioses", (Delegate)AddBiosAsync);
        routes.MapDelete("/bioses", DeleteBios);
    }

    private static Task<JsonNode?> ReadPreferenceBodyAsync(HttpContext c) =>
        JsonNode.ParseAsync(c.Request.Body, documentOptions: new() { AllowDuplicateProperties = false },
            cancellationToken: c.RequestAborted);

    internal static JsonObject Preference(HttpContext c) => RequestPreference(c).DeepClone().AsObject();

    internal static string[] EnabledPlatforms(HttpContext c) =>
        PlatformNames(RequestPreference(c)["ui"]!["platforms"]!.AsArray()).ToArray();

    private static JsonObject RequestPreference(HttpContext c)
    {
        if (c.Items[PreferenceCacheKey] is JsonObject cached)
            return cached;
        if (Current(c) is not { } user)
            return PlatformRegistry.DefaultPreference();

        using var db = Open(c);
        var result = ResolvePreference(c, db, ReadPreference(db, user.Id));
        c.Items[PreferenceCacheKey] = result;
        return result;
    }

    private static UserPreferenceRow? ReadPreference(SqliteConnection db, string userId, SqliteTransaction? tx = null) =>
        db.QueryFirstOrDefault<UserPreferenceRow>("""
            SELECT id, user_id, emulator, input, ui FROM user_preferences
            WHERE user_id = @UserId AND status = 1 LIMIT 1
            """, new { UserId = userId }, tx);

    private static JsonObject PreferenceSection(string? json) =>
        !string.IsNullOrEmpty(json) && JsonNode.Parse(json) is JsonObject section ? section : new JsonObject();

    private static string? PreferenceText(JsonNode? value) =>
        value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;

    private static IEnumerable<string> PlatformNames(JsonArray platforms) =>
        platforms.Select(PreferenceText).OfType<string>().Where(KnownPlatform);

    private static JsonArray PlatformArray(IEnumerable<string> names) =>
        new(names.Select(name => JsonValue.Create(name)).ToArray());

    private static JsonObject MergePreference(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
        {
            if (value is null)
                target.Remove(key);
            else if (value is JsonObject nested)
                target[key] = MergePreference(target[key] as JsonObject ?? new JsonObject(), nested);
            else
                target[key] = value.DeepClone();
        }
        return target;
    }

    private static JsonObject ResolvePreference(HttpContext c, SqliteConnection db, UserPreferenceRow? row)
    {
        var result = PlatformRegistry.DefaultPreference();
        var input = PreferenceSection(row?.Input);
        var ui = PreferenceSection(row?.Ui);
        var explicitPlatforms = ui["platforms"] is JsonArray;
        if (!explicitPlatforms)
            ui.Remove("platforms");

        // A saved keyboard map is complete: missing entries are deliberately unbound.
        if (input["keyboardMapping"] is JsonObject)
            result["input"]!.AsObject().Remove("keyboardMapping");
        MergePreference(result["emulator"]!.AsObject(), PreferenceSection(row?.Emulator));
        MergePreference(result["input"]!.AsObject(), input);
        var resolvedUi = MergePreference(result["ui"]!.AsObject(), ui);
        var names = PlatformNames(resolvedUi["platforms"]!.AsArray()).ToList();

        if (!Options(c).EnableSharedRomLibrary)
        {
            resolvedUi["platforms"] = PlatformArray(names.Where(UploadPlatform));
            return result;
        }

        MergeMountedBioses(c, result);
        // Until the first explicit split selection, "amiga" also covers detected Amiga variants.
        var combined = resolvedUi["separateAmigaPlatforms"]?.GetValueKind() != JsonValueKind.True && names.Contains("amiga");
        if (!explicitPlatforms || combined)
        {
            var detected = db.Query<string>("""
                SELECT DISTINCT platform FROM roms
                WHERE user_id IS NULL AND status = 1 AND mounted_source IS NOT NULL
                  AND json_extract(mounted_source, '$.available') = 1
                """);
            names.AddRange(detected.Where(name => PlatformRegistry.All.TryGetValue(name, out var platform) &&
                (platform.AmigaVariant || !explicitPlatforms && !platform.MountedOnly)));
            names = names.Distinct().ToList();
        }
        resolvedUi["platforms"] = PlatformArray(names);
        return result;
    }

    private static JsonObject UpdatePreference(HttpContext c, JsonObject patch)
    {
        var userId = User(c).Id;
        var mounted = Options(c).EnableSharedRomLibrary;
        if (patch["emulator"] is JsonObject settings)
            FilterPostedBioses(settings);
        if (patch["ui"] is JsonObject ui && ui["platforms"] is JsonArray && mounted)
            ui["separateAmigaPlatforms"] = true;

        using var db = Open(c);
        // user_preferences has a non-unique user_id index. Serialize the read/merge/write.
        using var tx = db.BeginTransaction();
        var row = ReadPreference(db, userId, tx);
        var insert = row is null;
        row ??= new UserPreferenceRow { Id = Id(), UserId = userId, CreatedAt = Now() };
        row.UpdatedAt = Now();

        // Persist just the overrides. On an existing row a nested null removes the override.
        JsonObject Apply(string? json, JsonObject change) =>
            insert ? change : MergePreference(PreferenceSection(json), change);

        if (patch["emulator"] is JsonObject emulator)
            row.Emulator = Apply(row.Emulator, emulator).ToJsonString();
        if (patch["input"] is JsonObject input)
            row.Input = Apply(row.Input, input).ToJsonString();
        if (patch["ui"] is JsonObject changes)
        {
            var updated = Apply(row.Ui, changes);
            if (updated["platforms"] is JsonArray selected)
            {
                var names = PlatformNames(selected).ToHashSet();
                updated["platforms"] = PlatformArray(PlatformRegistry.All.Values
                    .Where(p => (mounted || !p.MountedOnly) && names.Contains(p.Name))
                    .Select(p => p.Name));
            }
            else
                updated.Remove("platforms");
            row.Ui = updated.ToJsonString();
        }

        db.Execute(insert ? """
            INSERT INTO user_preferences (id, user_id, created_at, updated_at, emulator, input, ui)
            VALUES (@Id, @UserId, @CreatedAt, @UpdatedAt, @Emulator, @Input, @Ui)
            """ : """
            UPDATE user_preferences SET updated_at = @UpdatedAt, emulator = @Emulator, input = @Input, ui = @Ui
            WHERE id = @Id AND user_id = @UserId AND status = 1
            """, row, tx);
        tx.Commit();
        c.Items.Remove(PreferenceCacheKey);
        return ResolvePreference(c, db, row);
    }
}
