using System.Text;
using System.Text.Json.Nodes;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal static partial class Api
{
    internal static void MapRoms(RouteGroupBuilder api)
    {
        var roms = api.MapGroup("/roms");
        string[] read = [HttpMethods.Get, HttpMethods.Head];
        roms.MapMethods("", read, (HttpContext c) => Results.Json(ListRoms(c)));
        roms.MapMethods("/search", read, SearchRoms);
        roms.MapMethods("/{id}", read, (HttpContext c, string id) => Results.Json(ReadDisplayedRom(c, id)));
        roms.MapPost("", (Delegate)CreateRom);
        roms.MapPatch("/{id}", PatchRom);
        roms.MapDelete("", (Delegate)DeleteRomBatch);
        roms.MapDelete("/{id}", (HttpContext c, string id) => DeleteRoms(c, [id]));
        roms.MapPost("/{id}/boxart", (HttpContext c, string id) => AddRomImage(c, id, thumbnail: false));
        roms.MapDelete("/{id}/boxart", DeleteRomBoxart);
        roms.MapPost("/{id}/thumbnail", (HttpContext c, string id) => AddRomImage(c, id, thumbnail: true));
        roms.MapDelete("/{id}/thumbnail/{**thumbnailId}", DeleteRomThumbnail);
    }

    private static readonly Dictionary<string, string> RomMetadataColumns = new()
    {
        ["gameDescription"] = "game_description",
        ["gameDeveloper"] = "game_developer",
        ["gameGenres"] = "game_genres",
        ["gameName"] = "game_name",
        ["gamePlayers"] = "game_players",
        ["gamePublisher"] = "game_publisher",
        ["gameReleaseDate"] = "game_release_date"
    };

    // Apply the gamelist before filtering, ordering and paging. A manual clear is not a missing value.
    private static string RomDisplayColumn(string field, string column)
    {
        var local = $"json_extract(mounted_source, '$.esde.metadata.{field}')";
        var conflictingYear = field == "gameReleaseDate"
            ? $"WHEN game_release_year != CAST(strftime('%Y', {local} / 1000, 'unixepoch') AS integer) THEN {column}"
            : "";
        return $"""
            CASE
                WHEN mounted_source IS NULL OR nullif(trim({column}), '') IS NOT NULL OR {local} IS NULL THEN {column}
                WHEN json_extract(mounted_source, '$.metadata') = 'manual'
                    AND json_extract(mounted_source, '$.manualMetadataFields') IS NULL THEN {column}
                WHEN '{field}' IN (SELECT value FROM json_each(mounted_source, '$.manualMetadataFields')) THEN {column}
                {conflictingYear}
                ELSE {local}
            END AS {column}
            """;
    }

    private static readonly string MountedRomColumns = $"""
        file_name, game_boxart_file_ids, game_thumbnail_file_ids, game_rating, game_release_year,
        launchbox_game_id, libretro_game_id, platform, raw_game_metadata, created_at, id, status,
        updated_at, file_id, user_id, mounted_source,
        {string.Join(",\n", RomMetadataColumns.Select(pair => RomDisplayColumn(pair.Key, pair.Value)))}
        """;

    private static string RomSelection(HttpContext c)
    {
        var table = Options(c).EnableSharedRomLibrary ? $"(SELECT {MountedRomColumns} FROM roms)" : "roms";
        return $"""
            FROM {table} r
            LEFT JOIN favorites f ON f.rom_id = r.id AND f.user_id = @UserId AND f.status = 1
            WHERE {Visible(c)}
            """;
    }

    private const string SelectRom = "SELECT r.*, (f.id IS NOT NULL) AS is_favorite";

    internal static JsonObject DisplayRom(HttpContext c, RomRow rom) => ReadDisplayedRom(c, rom.Id);

    private static JsonObject ReadDisplayedRom(HttpContext c, string id)
    {
        using var db = Open(c);
        object? row = db.QuerySingleOrDefault($"{SelectRom} {RomSelection(c)} AND r.id = @Id",
            new { Id = id, UserId = User(c).Id, OwnerId = OwnerId(c) });
        return row is not null ? Wire(row) : throw new ApiError(404, "ROM not found");
    }

    private static string BrowseRoms(HttpContext c, DynamicParameters args, string? platform, bool favorite)
    {
        args.Add("UserId", User(c).Id);
        args.Add("OwnerId", OwnerId(c));
        var from = RomSelection(c);
        if (favorite)
            from += " AND f.id IS NOT NULL";
        else if (Options(c).EnableSharedRomLibrary)
            from += $" AND {Ungrouped()}";

        if (!string.IsNullOrEmpty(platform))
        {
            args.Add("Platform", platform);
            return from + " AND r.platform = @Platform";
        }
        args.Add("Platforms", EnabledPlatforms(c));
        return from + " AND r.platform IN @Platforms";
    }

    internal static JsonObject ListRoms(HttpContext c, string? platform = null, bool favorite = false,
        int page = 1, int pageSize = 100, string orderBy = "name", string direction = "asc", string? gameFilter = null,
        string initial = "")
    {
        var args = new DynamicParameters();
        var from = BrowseRoms(c, args, platform, favorite);
        if (!string.IsNullOrEmpty(platform) && !string.IsNullOrEmpty(gameFilter))
        {
            var title = platform == "arcade"
                ? "coalesce(nullif(r.game_name, ''), json_extract(r.raw_game_metadata, '$.libretro.name'))"
                : "r.game_name";
            if (!gameFilter.Contains('\0') && gameFilter.Any(ch => !char.IsAscii(ch)))
            {
                args.Add("Filter", LiteralRomGlob(gameFilter));
                from += $" AND ({title} GLOB @Filter OR r.file_name GLOB @Filter)";
            }
            else
            {
                args.Add("Filter", gameFilter.ToLowerInvariant());
                from += $" AND (instr(lower({title}), @Filter) > 0 OR instr(lower(r.file_name), @Filter) > 0)";
            }
        }

        const string byName = "lower(r.file_name)";
        var column = orderBy switch
        {
            "added" => "r.created_at",
            "released" => "r.game_release_date",
            _ => byName
        };
        var sortDirection = direction == "desc" ? "DESC" : "ASC";
        var order = $"{column} IS NULL, {column} {sortDirection}";
        if (column != byName)
            order += $", {byName}";

        using var db = Open(c);
        if (platform is null || (orderBy != "title" && initial.Length == 0))
            return ReadPage();

        // The list displays metadata verbatim, then the cleaned leaf/arcade name, then the original filename.
        db.CreateFunction<string?, string, string?, string>("rom_title_key", (name, file, arcade) =>
        {
            if (string.IsNullOrEmpty(name))
                name = PageTitles.Rom(platform, file, arcade);
            return (string.IsNullOrEmpty(name) ? file : name).Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        }, isDeterministic: true);
        var byTitle = platform == "arcade"
            ? "rom_title_key(r.game_name, r.file_name, json_extract(r.raw_game_metadata, '$.libretro.name'))"
            : "rom_title_key(r.game_name, r.file_name, NULL)";
        if (initial == "#")
            from += $" AND {byTitle} NOT GLOB '[A-Z]*'";
        else if (initial.Length != 0)
        {
            args.Add("Initial", initial);
            from += $" AND substr({byTitle}, 1, 1) = @Initial";
        }
        if (orderBy == "title")
            order = $"{byTitle} {sortDirection}, {byName}, r.id";

        // Title keys can require a full platform scan. Cancel that work when the loader is abandoned.
        var ct = c.RequestAborted;
        using var interrupt = ct.Register(() => SQLitePCL.raw.sqlite3_interrupt(db.Handle));
        try
        {
            return ReadPage(ct);
        }
        catch (SqliteException) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }

        JsonObject ReadPage(CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var total = db.ExecuteScalar<int>($"SELECT count(*) {from}", args);
            args.Add("Size", pageSize);
            args.Add("Offset", ((long)page - 1) * pageSize);
            token.ThrowIfCancellationRequested();
            var rows = db.Query($"{SelectRom} {from} ORDER BY {order} LIMIT @Size OFFSET @Offset", args);
            var roms = new JsonArray(rows.Cast<object>().Select(Wire).ToArray());
            return new JsonObject
            {
                ["roms"] = WithResumeHints(c, db, roms),
                ["pagination"] = RomPagination(page, pageSize, total)
            };
        }
    }

    private static JsonObject RomPagination(double page, double size, int total) => new()
    {
        ["current"] = page,
        ["pages"] = double.IsFinite(total / size) ? Math.Ceiling(total / size) : null,
        ["size"] = size,
        ["total"] = total
    };

    // SQLite lower() folds ASCII only. GLOB brackets encode one literal or its single-rune case variants.
    private static string LiteralRomGlob(string filter)
    {
        var pattern = new StringBuilder("*");
        foreach (var ch in filter.EnumerateRunes())
        {
            if (ch.Value is '*' or '?' or '[')
            {
                pattern.Append('[').Append(ch).Append(']');
                continue;
            }
            var lower = Rune.ToLowerInvariant(ch);
            var upper = Rune.ToUpperInvariant(ch);
            if (ch == lower && ch == upper)
                pattern.Append(ch);
            else
                pattern.Append('[').Append(ch).Append(lower).Append(upper).Append(']');
        }
        return pattern.Append('*').ToString();
    }
}
