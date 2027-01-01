using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Dapper;

namespace EsWe.Service;

internal sealed partial class MountedLibrary(LibraryDb db, EsWeOptions options, IHttpClientFactory http,
    IHostApplicationLifetime lifetime, ILogger<MountedLibrary> logger) : BackgroundService
{
    internal LibraryDb Db { get; } = db;
    internal EsWeOptions Options { get; } = options;
    internal IHttpClientFactory Http { get; } = http;

    private static readonly ConditionalWeakTable<EsWeOptions, MountedSources> Configurations = new();
    private readonly MountedSources? _sources = ConfiguredSources(options);
    private readonly Lock _work = new();
    private readonly SemaphoreSlim _reschedule = new(0, 1);
    private TaskCompletionSource<bool>? _scan;
    private TaskCompletionSource<bool>? _afterScan;
    private Task _metadataJob = Task.CompletedTask;
    private CancellationToken _stopping = lifetime.ApplicationStopping;
    private const string SelectSettings = "SELECT * FROM mounted_library_settings WHERE id = 1";
    private volatile MountedLibrarySettingRow? _settings;
    private readonly MountedLibrarySettingRow _defaults = new()
    {
        AutomaticMetadata = options.SharedRomMetadataEnabled,
        ScanIntervalSeconds = options.SharedRomScanInterval
    };

    private static MountedSources? ConfiguredSources(EsWeOptions options) =>
        options.EnableSharedRomLibrary ? Configurations.GetValue(options, value => MountedSources.From(value)!) : null;

    internal static void ValidateConfiguration(EsWeOptions options) => ConfiguredSources(options);

    private MountedSources Sources => _sources != null && Options.EnableSharedRomLibrary && !_stopping.IsCancellationRequested
        ? _sources : throw new ApiError(404, "Mounted library is not enabled");

    internal bool AutomaticMetadataEnabled =>
        Options.EnableSharedRomLibrary && Options.SharedRomMetadataEnabled && _settings?.AutomaticMetadata == true;

    private static string ScanTime() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private void LoadSettings()
    {
        if (_settings != null) return;
        using var connection = Db.Open();
        var settings = connection.QuerySingleOrDefault<MountedLibrarySettingRow>(SelectSettings);
        if (settings == null)
        {
            using var transaction = BeginScanWrite(connection, _stopping);
            connection.Execute("""
                INSERT INTO mounted_library_settings (id, automatic_metadata, scan_interval_seconds, updated_at)
                VALUES (1, @AutomaticMetadata, @ScanIntervalSeconds, @Now) ON CONFLICT(id) DO NOTHING
                """, new { _defaults.AutomaticMetadata, _defaults.ScanIntervalSeconds, Now = Api.Now() }, transaction);
            settings = connection.QuerySingle<MountedLibrarySettingRow>(SelectSettings, transaction: transaction);
            transaction.Commit();
        }
        if (settings.ScanIntervalSeconds is < 0 or > 86400)
            throw new InvalidDataException("Invalid mounted library settings");
        lock (_work) _settings ??= settings;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (_sources != null) RequestScan();
        return base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_sources == null) return;
        // Kestrel can be draining a POST that is waiting for this very scan.
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, lifetime.ApplicationStopping);
        _stopping = shutdown.Token;
        try
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
            await started.Task.WaitAsync(_stopping);

            while (!_stopping.IsCancellationRequested)
            {
                var seconds = (_settings ?? _defaults).ScanIntervalSeconds;
                var signaled = await _reschedule.WaitAsync(seconds == 0 ? Timeout.Infinite : seconds * 1000, _stopping);
                lock (_work)
                {
                    // A settings change alone resets the timer. A timeout requests a periodic scan.
                    if (signaled && _scan == null) continue;
                    _scan ??= NewScan();
                }
                RunScan(_sources, _stopping);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        finally
        {
            lock (_work)
            {
                _scan?.TrySetResult(false);
                _afterScan?.TrySetResult(false);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        Task pending;
        lock (_work) pending = _metadataJob;
        try
        {
            await pending.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
    }

    internal void ScheduleMetadata(string? platform, bool retryArtwork, bool artworkOnly, bool automatic = false)
    {
        lock (_work)
        {
            if (automatic)
            {
                if (!AutomaticMetadataEnabled || _stopping.IsCancellationRequested ||
                    _snapshot is not { Running: false, Success: not null, Error: null }) return;
            }
            else
            {
                _ = Sources;
                if (!Options.SharedRomMetadataEnabled)
                    throw new ApiError(403, "Mounted metadata network access is disabled by server policy");
            }
            if (_metadataJob.IsCompleted)
                _metadataJob = EnrichAsync(platform, retryArtwork, artworkOnly, automatic, _stopping);
        }
    }

    private TaskCompletionSource<bool> NewScan(TaskCompletionSource<bool>? pending = null)
    {
        _snapshot = _snapshot with { Started = ScanTime(), Running = true, Error = null };
        return pending ?? new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private TaskCompletionSource<bool> RequestScan(bool afterCurrent = false)
    {
        lock (_work)
        {
            _ = Sources;
            if (_scan == null)
            {
                _scan = NewScan();
                if (_reschedule.CurrentCount == 0) _reschedule.Release();
            }
            else if (afterCurrent)
                return _afterScan ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            return _scan;
        }
    }

    private void RunScan(MountedSources sources, CancellationToken ct)
    {
        ScanSnapshot result;
        try
        {
            ct.ThrowIfCancellationRequested();
            LoadSettings();
            result = PerformScan(sources, ct);
        }
        catch (Exception error)
        {
            ct.ThrowIfCancellationRequested();
            logger.LogError(error, "Mounted scan failed; previous index preserved");
            result = _snapshot with { Running = false, Error = error.Message, Finished = ScanTime() };
        }
        lock (_work)
        {
            _snapshot = result;
            _scan!.SetResult(result.Error == null);
            _scan = null;
            // A scan already in flight may have read the overlay before the last atomic rename.
            if (_afterScan != null)
            {
                _scan = NewScan(_afterScan);
                _afterScan = null;
                if (_reschedule.CurrentCount == 0) _reschedule.Release();
            }
        }
        if (result.Error == null) ScheduleMetadata(null, false, false, automatic: true);
    }

    internal async Task<JsonObject> RescanAsync()
    {
        if (!await RequestScan().Task)
            throw new ApiError(503, "Mounted scan failed; previous index preserved. See scan status.");
        return Status();
    }

    internal async Task RefreshEsdeOverlayAsync(CancellationToken ct)
    {
        if (!await RequestScan(afterCurrent: true).Task.WaitAsync(ct))
            throw new ApiError(503, "Mounted scan failed; previous index preserved. See scan status.");
    }

    internal JsonObject UpdateSettings(bool? automatic, int? seconds)
    {
        _ = Sources;
        if ((automatic == null && seconds == null) || seconds is < 0 or > 86400)
            throw new ApiError(400, "Invalid mounted library settings");
        LoadSettings();
        lock (_work)
        {
            using var connection = Db.Open();
            _settings = connection.QuerySingle<MountedLibrarySettingRow>("""
                UPDATE mounted_library_settings
                SET automatic_metadata = coalesce(@Automatic, automatic_metadata),
                    scan_interval_seconds = coalesce(@Seconds, scan_interval_seconds), updated_at = @Now
                WHERE id = 1 RETURNING *
                """, new { Automatic = automatic, Seconds = seconds, Now = Api.Now() });
            if (_reschedule.CurrentCount == 0) _reschedule.Release();
        }
        ScheduleMetadata(null, false, false, automatic: true);
        return Status();
    }

    internal JsonObject Status()
    {
        _ = Sources;
        var scan = _snapshot;
        using var connection = Db.Open();
        var settings = _settings ?? connection.QuerySingleOrDefault<MountedLibrarySettingRow>(SelectSettings) ?? _defaults;
        var rows = connection.Query<(string Platform, int Indexed, int Unsupported, int Unavailable)>($"""
            SELECT r.platform,
                sum(json_extract(r.mounted_source, '$.available') = 1),
                sum(json_extract(r.mounted_source, '$.available') = 1 AND
                    json_extract(r.mounted_source, '$.unsupportedReason') IS NOT NULL),
                sum(json_extract(r.mounted_source, '$.available') = 0)
            FROM roms r WHERE r.status = 1 AND r.user_id IS NULL AND r.mounted_source IS NOT NULL
                AND (json_extract(r.mounted_source, '$.available') = 0 OR {Api.Ungrouped()})
            GROUP BY r.platform ORDER BY r.platform
            """).AsList();
        var platforms = new JsonArray();
        foreach (var row in rows)
        {
            if (row.Indexed != 0)
                platforms.Add(new JsonObject
                {
                    ["platform"] = row.Platform,
                    ["indexed"] = row.Indexed,
                    ["unsupported"] = row.Unsupported
                });
        }
        var status = new JsonObject
        {
            ["biosCount"] = scan.Bios.Files.Count,
            ["indexed"] = rows.Sum(row => row.Indexed),
            ["unavailable"] = rows.Sum(row => row.Unavailable),
            ["unsupported"] = rows.Sum(row => row.Unsupported),
            ["platforms"] = platforms,
            ["running"] = scan.Running,
            ["warnings"] = new JsonArray(scan.Warnings.Select(message => JsonValue.Create(message)).ToArray()),
            ["settings"] = new JsonObject
            {
                ["automaticMetadata"] = settings.AutomaticMetadata,
                ["scanIntervalSeconds"] = settings.ScanIntervalSeconds
            },
            ["networkAllowed"] = Options.SharedRomMetadataEnabled,
            ["automaticMetadataEnabled"] = settings.AutomaticMetadata && Options.SharedRomMetadataEnabled,
            ["metadata"] = MetadataProgress()
        };
        if (scan.Error != null) status["error"] = scan.Error;
        if (scan.Started != null) status["lastScanStartedAt"] = scan.Started;
        if (scan.Finished != null) status["lastScanFinishedAt"] = scan.Finished;
        if (scan.Success != null) status["lastSuccessfulScanAt"] = scan.Success;
        return status;
    }
}
