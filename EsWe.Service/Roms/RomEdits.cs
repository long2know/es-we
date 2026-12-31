using System.Globalization;
using System.Text.Json.Nodes;
using Dapper;

namespace EsWe.Service;

internal static partial class Api
{
    private const string RomBoxart = "gameBoxartFileIds";
    private const string RomThumbnails = "gameThumbnailFileIds";

    private static async Task<IResult> PatchRom(HttpContext c, string id)
    {
        var form = await RomInput.FormAsync(c);
        var changes = new Dictionary<string, object?>();
        foreach (var key in RomMetadataColumns.Keys.Prepend(RomBoxart).Append(RomThumbnails))
        {
            var value = form.Text(key);
            if (value is null)
                continue;
            changes[key] = (key, value) switch
            {
                (_, "") => null,
                ("gamePlayers", _) => RomInteger(value),
                ("gameReleaseDate", _) => RomReleaseDate(c, value),
                _ => value
            };
        }
        if (form.Failure is { } failure)
            return failure;
        return Results.Json(UpdateRom(c, EditableRom(c, id), changes));
    }

    private static long? RomInteger(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        var number = RomNumber(value);
        return number is >= long.MinValue and <= long.MaxValue ? (long)Math.Truncate(number) : null;
    }

    private static long? RomReleaseDate(HttpContext c, string value)
    {
        var format = Preference(c)["ui"]?["dateFormat"]?.ToString();
        if (format is null or "auto")
        {
            format = PageTitles.Detect(c.Request) switch
            {
                "cs" or "es" or "fr" or "it" or "pt" => "dd/MM/yyyy",
                "de" or "ru" => "dd.MM.yyyy",
                "ja" or "ko" or "zh-CN" or "zh-TW" => "yyyy/MM/dd",
                _ => "MM/dd/yyyy"
            };
        }
        if (format is not ("dd/MM/yyyy" or "dd.MM.yyyy" or "yyyy/MM/dd" or "yyyy-MM-dd" or "MM/dd/yyyy"))
            return null;
        return DateTimeOffset.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
            out var date) ? date.ToUnixTimeMilliseconds() : null;
    }

    private static bool SameRomValue(string field, object? previous, object? submitted)
    {
        static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
        if (previous is string before && submitted is string after)
            return Normalize(before) == Normalize(after);
        if (field == "gameReleaseDate" && previous is long original && submitted is long date)
            return DateTimeOffset.FromUnixTimeMilliseconds(original).Date == DateTimeOffset.FromUnixTimeMilliseconds(date).Date;
        return Equals(previous is "" ? null : previous, submitted is "" ? null : submitted);
    }

    private static void MountedEdits(Dictionary<string, object?> changes, IDictionary<string, object?> displayed)
    {
        var edited = new List<string>();
        foreach (var (field, column) in RomMetadataColumns)
        {
            if (!changes.TryGetValue(field, out var value))
                continue;
            if (SameRomValue(field, displayed[column], value))
                changes.Remove(field);
            else
                edited.Add(field);
        }
        if (changes.TryGetValue(RomThumbnails, out var thumbnails) && Equals(thumbnails, displayed["game_thumbnail_file_ids"]))
            changes.Remove(RomThumbnails);
        if (changes.Count == 0)
            return;

        var source = JsonNode.Parse((string)displayed["mounted_source"]!)!.AsObject();
        if (changes.ContainsKey(RomBoxart))
        {
            source["artwork"] = "manual";
            source.Remove("artworkError");
        }
        if (edited.Contains("gameName"))
            source.Remove("catalogMatch");

        // Older manual entries protected every field. New edits protect only changes, including clears.
        IEnumerable<string> previous = source["manualMetadataFields"] is JsonArray manual
            ? manual.Select(field => field!.GetValue<string>())
            : source["metadata"]?.ToString() == "manual" ? RomMetadataColumns.Keys : [];
        source["manualMetadataFields"] = new JsonArray(previous.Concat(edited).Distinct()
            .Select(field => JsonValue.Create(field)).ToArray());
        source["metadata"] = "manual";
        source.Remove("metadataError");
        changes["mountedSource"] = source.ToJsonString();
    }

    private static ApiError StaleRomEdit() => new(409,
        "The game changed; reload or search again. The newer edit was preserved", "metadata-stale");

    private static JsonObject UpdateRom(HttpContext c, RomRow existing, Dictionary<string, object?> changes)
    {
        foreach (var field in new[] { RomBoxart, RomThumbnails })
        {
            if (changes.GetValueOrDefault(field) is string ids &&
                ids.Split(',').Any(id => id.Trim().StartsWith("mounted/esde/", StringComparison.Ordinal)))
                throw new ApiError(400, "Mounted ES-DE media cannot be attached or edited");
        }

        using var db = Open(c);
        var args = new DynamicParameters(new { existing.Id, UserId = User(c).Id, Now = Now() });
        var guard = "id = @Id AND status = 1";
        var columns = "*";
        if (existing.MountedSource is not null)
        {
            columns = MountedRomColumns;
            guard += " AND mounted_source = @Original AND updated_at = @Updated";
            args.Add("Original", existing.MountedSource);
            args.Add("Updated", existing.UpdatedAt);
            var displayed = db.QuerySingleOrDefault($"SELECT {columns} FROM roms WHERE {guard}", args)
                as IDictionary<string, object?> ?? throw StaleRomEdit();
            MountedEdits(changes, displayed);
            if (changes.Count == 0)
                return Wire(displayed);
        }
        else
            guard += " AND user_id = @UserId AND mounted_source IS NULL";

        var assignments = new List<string> { "updated_at = @Now" };
        foreach (var (field, value) in changes)
        {
            var column = field switch
            {
                RomBoxart => "game_boxart_file_ids",
                RomThumbnails => "game_thumbnail_file_ids",
                "mountedSource" => "mounted_source",
                _ => RomMetadataColumns[field]
            };
            assignments.Add($"{column} = @{field}");
            args.Add(field, value);
        }
        object? updated = db.QuerySingleOrDefault($"""
            UPDATE roms SET {string.Join(", ", assignments)} WHERE {guard} RETURNING {columns}
            """, args);
        return updated is not null ? Wire(updated) : throw StaleRomEdit();
    }

    private static async Task<IResult> AddRomImage(HttpContext c, string id, bool thumbnail)
    {
        var form = await RomInput.FormAsync(c);
        var file = form.File();
        if (form.Failure is { } failure)
            return failure;

        var rom = EditableRom(c, id);
        var fileId = $"attachments/{User(c).Id}/{rom.Platform}/{rom.Id}/{Id()}{RomFileExtension(file!.FileName)}";
        await using var data = file.OpenReadStream();
        await Storage.PutAsync(Options(c), fileId, data, c.RequestAborted);
        var field = thumbnail ? RomThumbnails : RomBoxart;
        var ids = thumbnail && rom.GameThumbnailFileIds is not null ? $"{rom.GameThumbnailFileIds},{fileId}" : fileId;
        var updated = UpdateRom(c, rom, new() { [field] = ids });
        return Results.Json(updated[field]);
    }

    private static IResult DeleteRomBoxart(HttpContext c, string id)
    {
        UpdateRom(c, EditableRom(c, id), new() { [RomBoxart] = null });
        return JsonNull();
    }

    private static IResult DeleteRomThumbnail(HttpContext c, string id, string? thumbnailId)
    {
        if (string.IsNullOrEmpty(thumbnailId))
            throw new ApiError(404, "Not Found");
        var rom = EditableRom(c, id);
        var fileId = thumbnailId.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);
        var ids = rom.GameThumbnailFileIds?.Split(',').Where(value => value != fileId).ToArray() ?? [];
        var updated = UpdateRom(c, rom, new() { [RomThumbnails] = ids.Length == 0 ? null : string.Join(',', ids) });
        return updated[RomThumbnails] is { } value ? Results.Json(value) : JsonNull();
    }
}
