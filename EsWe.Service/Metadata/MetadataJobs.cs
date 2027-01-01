using System.Globalization;
using System.Text.Json.Nodes;
using Dapper;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private sealed record MetadataJob(bool Automatic, bool RetryArtwork)
    {
        internal Dictionary<string, Task<GameCatalog>> Catalogs { get; } = new();
    }

    private readonly Lock progressLock = new();
    private JsonObject progress = new() { ["running"] = false, ["processed"] = 0, ["total"] = 0, ["errors"] = 0 };

    internal JsonObject MetadataProgress()
    {
        lock (progressLock)
            return progress.DeepClone().AsObject();
    }

    private static string ProgressTime() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private const string MetadataCandidates = """
        r.status = 1 AND r.user_id IS NULL AND json_extract(r.mounted_source, '$.available') = 1
        AND (@Platform IS NULL OR r.platform = @Platform)
        AND json_extract(r.mounted_source, '$.metadata') != 'manual'
        AND (@ArtworkOnly = 0 OR (r.game_boxart_file_ids IS NULL AND r.game_name IS NOT NULL))
        """;

    private string[] MetadataIds(string? platform, bool artworkOnly, bool automatic)
    {
        using var connection = Db.Open();
        return connection.Query<string>($"""
            SELECT r.id FROM roms r
            WHERE {MetadataCandidates} AND {Api.Ungrouped()}
            AND (@ArtworkOnly = 1 OR r.platform NOT IN @CatalogOnlyPlatforms)
            AND (@Automatic = 0
                OR json_extract(r.mounted_source, '$.metadata') IN ('pending', 'disabled')
                OR (r.platform IN ('amiga', 'amiga600', 'amiga1200', 'amigacd32', 'cdtv')
                    AND json_extract(r.mounted_source, '$.amigaCatalogVersion') IS NULL
                    AND json_extract(r.mounted_source, '$.metadata') IN ('ready', 'error')
                    AND (r.game_name IS NULL OR json_extract(r.mounted_source, '$.metadataOutcome') = 'no-match'
                        OR (r.game_boxart_file_ids IS NULL AND json_extract(r.mounted_source, '$.artwork') IN ('missing', 'error'))))
                OR (json_extract(r.mounted_source, '$.metadata') = 'error'
                    AND coalesce(json_extract(r.mounted_source, '$.metadataAttemptedAt'), 0) < @RetryBefore))
            ORDER BY r.id
            """, new { Platform = platform, ArtworkOnly = artworkOnly, Automatic = automatic, CatalogOnlyPlatforms,
                RetryBefore = Api.Now() - 300_000 })
            .ToArray();
    }

    private RomRow? MetadataCandidate(string id, string? platform, bool artworkOnly)
    {
        using var connection = Db.Open();
        return connection.QuerySingleOrDefault<RomRow>($"""
            SELECT r.* FROM roms r WHERE r.id = @Id AND {MetadataCandidates} AND {Api.Ungrouped()}
            """, new { Id = id, Platform = platform, ArtworkOnly = artworkOnly });
    }

    internal async Task EnrichAsync(string? platform, bool retryArtwork, bool artworkOnly, bool automatic,
        CancellationToken ct)
    {
        if (!Options.EnableSharedRomLibrary || !Options.SharedRomMetadataEnabled || (automatic && !AutomaticMetadataEnabled))
            return;
        lock (progressLock)
        {
            if (progress["running"]!.GetValue<bool>()) return;
            progress = new JsonObject
            {
                ["operation"] = artworkOnly ? "artwork" : "metadata",
                ["lastStartedAt"] = ProgressTime(),
                ["running"] = true,
                ["errors"] = 0,
                ["processed"] = 0,
                ["total"] = 0
            };
        }
        try
        {
            var ids = MetadataIds(platform, artworkOnly, automatic);
            lock (progressLock)
                progress["total"] = ids.Length;
            await Task.Yield();
            var job = new MetadataJob(automatic, retryArtwork);
            int processed = 0, errors = 0;
            foreach (var id in ids)
            {
                if (ct.IsCancellationRequested || !Options.SharedRomMetadataEnabled ||
                    (automatic && !AutomaticMetadataEnabled)) break;
                string? failure = null;
                try
                {
                    // Re-read before each operation: a user can edit, hide or rescan while this job runs.
                    if (MetadataCandidate(id, platform, artworkOnly) is { } rom)
                    {
                        var source = MetadataSource(rom);
                        if (source["playlist"]?["inferred"]?.GetValue<bool>() == true)
                            CheckMetadataSource(rom, source);
                        if (artworkOnly)
                        {
                            if (await RetryCoverAsync(rom, source, job, ct) == "error") errors++;
                        }
                        else
                        {
                            await EnrichRomAsync(rom, source, job, null, ct);
                            if (source["artwork"]?.GetValue<string>() == "error") errors++;
                        }
                    }
                }
                catch (Exception error) when (!ct.IsCancellationRequested)
                {
                    errors++;
                    failure = MetadataErrorMessage(error);
                }
                lock (progressLock)
                {
                    progress["processed"] = ++processed;
                    progress["errors"] = errors;
                    if (failure != null) progress["error"] = failure;
                }
                if (processed % 50 == 0 && processed < ids.Length)
                    await Task.Delay(1000, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            lock (progressLock)
                progress["error"] = MetadataErrorMessage(error);
        }
        finally
        {
            lock (progressLock)
            {
                progress["running"] = false;
                progress["lastFinishedAt"] = ProgressTime();
            }
        }
    }

    private RomRow SaveMetadata(RomRow rom, JsonObject source)
    {
        using var connection = Db.Open();
        var parameters = new DynamicParameters(rom);
        parameters.Add("NextSource", source.ToJsonString());
        parameters.Add("Now", Api.Now());
        // Finish RETURNING before COMMIT so SQLite can wait for concurrent status readers.
        using var transaction = connection.BeginTransaction();
        var updated = connection.QuerySingleOrDefault<RomRow>("""
            UPDATE roms SET mounted_source = @NextSource, updated_at = max(updated_at + 1, @Now),
                game_boxart_file_ids = @GameBoxartFileIds, game_description = @GameDescription,
                game_developer = @GameDeveloper, game_genres = @GameGenres, game_name = @GameName,
                game_players = @GamePlayers, game_publisher = @GamePublisher, game_rating = @GameRating,
                game_release_date = @GameReleaseDate, game_release_year = @GameReleaseYear,
                launchbox_game_id = @LaunchboxGameId, libretro_game_id = @LibretroGameId,
                raw_game_metadata = @RawGameMetadata
            WHERE id = @Id AND status = 1 AND user_id IS NULL AND mounted_source = @MountedSource
                AND updated_at = @UpdatedAt
            RETURNING *
            """, parameters, transaction) ?? throw MetadataStale();
        transaction.Commit();
        return updated;
    }
}
