using System.Globalization;
using Dapper;

namespace EsWe.Service;

internal static partial class Api
{
    // A reused content ID must not be removed between an upload's existence check and insert.
    private static readonly SemaphoreSlim RomFileChanges = new(1, 1);

    private static string RomFileExtension(string name)
    {
        var leaf = name[(Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\')) + 1)..];
        var dot = leaf.LastIndexOf('.');
        return dot > 0 && leaf != ".." ? leaf[dot..] : "";
    }

    private static void CheckRomLimit(HttpContext c)
    {
        var options = Options(c);
        var limit = options.MaxRomCount;
        if (options.MaxRomCount2026 != 0 &&
            DateTimeOffset.TryParse(SupabaseCreatedAt(c), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal,
                out var created) && created >= new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))
            limit = options.MaxRomCount2026;
        if (limit == 0)
            return;
        using var db = Open(c);
        var count = db.ExecuteScalar<long>("SELECT count(*) FROM roms WHERE user_id = @Id AND status = 1", User(c));
        if (count >= limit)
            throw new ApiError(400, RomErrors(c, limit).Limit);
    }

    private static async Task<IResult> CreateRom(HttpContext c)
    {
        var form = await RomInput.FormAsync(c);
        var file = form.File()!;
        var md5 = form.Text("md5");
        var platform = form.Platform(upload: true)!;
        if (form.Failure is { } failure)
            return failure;

        var options = Options(c);
        var user = User(c);
        if (options.EnableSharedRomLibrary && options.SharedLibraryOnly || user.LibraryMode == 1)
            throw new ApiError(403, RomErrors(c).Shared);
        CheckRomLimit(c);

        var name = Path.GetFileName(file.FileName.Replace('\\', '/'));
        var extension = RomFileExtension(name).ToLowerInvariant();
        if (!PlatformRegistry.All[platform].FileExtensions.Contains(extension))
            throw new ApiError(400, $"File extension {extension} is not supported for platform {platform}");

        var info = await IdentifyUpload(c, platform, name, md5);
        var digest = await FilePartialDigestAsync(file, c.RequestAborted);
        var fileId = $"roms/{platform}/{digest}{extension}";
        var upload = new RomRow { Id = Id(), FileId = fileId, FileName = name, Platform = platform, UserId = user.Id };
        ApplyUploadMetadata(upload, info);

        await RomFileChanges.WaitAsync(c.RequestAborted);
        try
        {
            CheckRomLimit(c);
            if (!File.Exists(Storage.PathFor(options, fileId)))
            {
                await using var data = file.OpenReadStream();
                await Storage.PutAsync(options, fileId, data, c.RequestAborted);
            }

            upload.UpdatedAt = upload.CreatedAt = Now();
            using var db = Open(c);
            using var tx = db.BeginTransaction();
            // Re-uploading the same name preserves the ROM identity, artwork and fields the provider omitted.
            var saved = db.QuerySingleOrDefault<RomRow>("""
                UPDATE roms SET file_id = @FileId, updated_at = @UpdatedAt,
                    game_developer = coalesce(@GameDeveloper, game_developer),
                    game_genres = coalesce(@GameGenres, game_genres),
                    game_name = coalesce(@GameName, game_name),
                    game_players = coalesce(@GamePlayers, game_players),
                    game_publisher = coalesce(@GamePublisher, game_publisher),
                    game_release_date = coalesce(@GameReleaseDate, game_release_date),
                    game_release_year = coalesce(@GameReleaseYear, game_release_year),
                    launchbox_game_id = coalesce(@LaunchboxGameId, launchbox_game_id),
                    libretro_game_id = coalesce(@LibretroGameId, libretro_game_id),
                    raw_game_metadata = coalesce(@RawGameMetadata, raw_game_metadata)
                WHERE id = (
                    SELECT id FROM roms WHERE user_id = @UserId AND platform = @Platform
                        AND file_name = @FileName AND status = 1 AND mounted_source IS NULL LIMIT 1
                )
                RETURNING *
                """, upload, tx) ?? db.QuerySingle<RomRow>("""
                INSERT INTO roms (id, created_at, updated_at, user_id, platform, file_id, file_name,
                    game_developer, game_genres, game_name, game_players, game_publisher, game_release_date,
                    game_release_year, launchbox_game_id, libretro_game_id, raw_game_metadata)
                VALUES (@Id, @CreatedAt, @UpdatedAt, @UserId, @Platform, @FileId, @FileName,
                    @GameDeveloper, @GameGenres, @GameName, @GamePlayers, @GamePublisher, @GameReleaseDate,
                    @GameReleaseYear, @LaunchboxGameId, @LibretroGameId, @RawGameMetadata)
                RETURNING *
                """, upload, tx);
            tx.Commit();
            return Results.Json(Wire(saved));
        }
        finally
        {
            RomFileChanges.Release();
        }
    }

    private static async Task<IResult> DeleteRomBatch(HttpContext c)
    {
        var query = RomInput.Query(c);
        var ids = query.Text("ids", required: true);
        if (query.Failure is { } failure)
            return failure;
        return await DeleteRoms(c, ids!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct().ToArray());
    }

    private static async Task<IResult> DeleteRoms(HttpContext c, string[] ids)
    {
        if (ids.Length == 0)
            return JsonNull();
        foreach (var id in ids)
        {
            if (EditableRom(c, id).MountedSource is not null)
                throw new ApiError(403, RomErrors(c).Mounted);
        }

        await RomFileChanges.WaitAsync(c.RequestAborted);
        try
        {
            var userId = User(c).Id;
            using var db = Open(c);
            using var tx = db.BeginTransaction();
            var deleted = db.Query<(string Id, string FileId)>("""
                UPDATE roms SET status = 0, updated_at = @Now
                WHERE id IN @Ids AND user_id = @UserId AND status = 1 AND mounted_source IS NULL
                RETURNING id, file_id
                """, new { Ids = ids, UserId = userId, Now = Now() }, tx).AsList();
            db.Execute("""
                UPDATE launch_records SET status = 0, updated_at = @Now
                WHERE user_id = @UserId AND rom_id IN @Ids
                """, new { UserId = userId, Ids = deleted.Select(row => row.Id).ToArray(), Now = Now() }, tx);

            var files = deleted.Select(row => row.FileId).Where(file => file.StartsWith("roms/", StringComparison.Ordinal))
                .ToHashSet(StringComparer.Ordinal);
            files.ExceptWith(db.Query<string>("SELECT file_id FROM roms WHERE status = 1 AND file_id IN @Ids",
                new { Ids = files.ToArray() }, tx));
            tx.Commit();

            foreach (var file in files)
            {
                try
                {
                    Storage.Delete(Options(c), file);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or ApiError)
                {
                    // Storage cleanup is best effort; the library transaction is already committed.
                }
            }
            return JsonNull();
        }
        finally
        {
            RomFileChanges.Release();
        }
    }
}
