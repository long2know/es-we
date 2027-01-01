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
    private readonly Lock _settingsWrite = new();
    private readonly SemaphoreSlim _reschedule = new(0, 1);
    private ScanJob? _scan;
    private ScanJob? _afterScan;
    private Task _metadataJob = Task.CompletedTask;
    private CancellationToken _stopping = lifetime.ApplicationStopping;
    private const string SelectSettings = "SELECT * FROM mounted_library_settings WHERE id = 1";
    private volatile MountedLibrarySettingRow? _settings;
    private readonly MountedLibrarySettingRow _defaults = new()
    {
        AutomaticMetadata = options.SharedRomScanInterval > 0 && options.SharedRomMetadataEnabled,
        ScanIntervalSeconds = options.SharedRomScanInterval
    };

    private enum ScanOutcome { Scanned, Restored, Canceled, Failed }

    private sealed class ScanJob
    {
        internal bool MayRestore { get; set; }
        internal CancellationTokenSource Cancellation { get; } = new();
        internal TaskCompletionSource<ScanOutcome> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal void Finish(ScanOutcome outcome)
        {
            Cancellation.Dispose();
            Completion.TrySetResult(outcome);
        }
    }

    private static MountedSources? ConfiguredSources(EsWeOptions options) =>
        options.EnableSharedRomLibrary ? Configurations.GetValue(options, value => MountedSources.From(value)!) : null;

    internal static void ValidateConfiguration(EsWeOptions options) => ConfiguredSources(options);

    private MountedSources Sources => _sources != null && Options.EnableSharedRomLibrary && !_stopping.IsCancellationRequested
        ? _sources : throw new ApiError(404, "Mounted library is not enabled");

    internal bool AutomaticMetadataEnabled =>
        Options.EnableSharedRomLibrary && Options.SharedRomMetadataEnabled && _settings?.AutomaticMetadata == true;

    private static string ScanTime() =>
        DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private void LoadSettings(CancellationToken ct)
    {
        if (_settings != null) return;
        using var connection = Db.Open();
        var settings = connection.QuerySingleOrDefault<MountedLibrarySettingRow>(SelectSettings);
        if (settings == null)
        {
            using var transaction = BeginScanWrite(connection, ct);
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
        if (_sources != null) _ = RequestScan(startup: true);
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
                ScanJob job;
                lock (_work)
                {
                    if (_scan == null)
                    {
                        if (signaled) continue;
                        // The old timer can expire while a settings change is waiting on SQLite.
                        lock (_settingsWrite)
                        {
                            if (seconds != (_settings ?? _defaults).ScanIntervalSeconds) continue;
                            _scan = NewScan();
                        }
                    }
                    job = _scan;
                }
                using var scan = CancellationTokenSource.CreateLinkedTokenSource(_stopping, job.Cancellation.Token);
                RunScan(_sources, job, scan.Token);
            }
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        finally
        {
            lock (_work)
            {
                _snapshot = _snapshot with { Progress = null, Restoring = false };
                _scan?.Finish(ScanOutcome.Failed);
                _afterScan?.Finish(ScanOutcome.Failed);
                _scan = _afterScan = null;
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
                if (!artworkOnly && platform != null) RequireIdentificationProvider(platform);
            }
            if (_metadataJob.IsCompleted)
                _metadataJob = EnrichAsync(platform, retryArtwork, artworkOnly, automatic, _stopping);
        }
    }

    private static ScanSnapshot StartingScan(ScanSnapshot previous, bool startup = false) => previous with
    {
        Started = ScanTime(),
        Progress = new(startup ? "index" : "roms"),
        Restoring = false,
        Error = null
    };

    private ScanJob NewScan(bool startup = false)
    {
        _snapshot = StartingScan(_snapshot, startup);
        return new ScanJob { MayRestore = startup };
    }

    private Task<ScanOutcome> RequestScan(bool afterCurrent = false, bool startup = false)
    {
        lock (_work)
        {
            _ = Sources;
            if (_scan == null)
            {
                _scan = NewScan(startup);
                if (_reschedule.CurrentCount == 0) _reschedule.Release();
            }
            else if (afterCurrent || _snapshot.Restoring)
                return (_afterScan ??= new()).Completion.Task;
            else
                _scan.MayRestore = false;
            return _scan.Completion.Task;
        }
    }

    private bool BeginRestore()
    {
        lock (_work)
        {
            // An explicit request arriving before restoration starts upgrades this job to a full scan.
            if (_scan?.MayRestore != true || _settings?.ScanIntervalSeconds != 0) return false;
            _snapshot = _snapshot with { Restoring = true };
            return true;
        }
    }

    private void RunScan(MountedSources sources, ScanJob job, CancellationToken ct)
    {
        ScanSnapshot result;
        ScanOutcome outcome;
        try
        {
            LoadSettings(ct);
            ct.ThrowIfCancellationRequested();
            var restored = job.MayRestore && _settings?.ScanIntervalSeconds == 0 ? RestoreSavedIndex(sources, ct) : null;
            result = restored ?? PerformScan(sources, ct);
            outcome = restored == null ? ScanOutcome.Scanned : ScanOutcome.Restored;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested && !_stopping.IsCancellationRequested)
        {
            result = _snapshot with { Progress = null, Restoring = false, Finished = ScanTime() };
            outcome = ScanOutcome.Canceled;
        }
        catch (Exception error)
        {
            _stopping.ThrowIfCancellationRequested();
            logger.LogError(error, "Mounted scan failed; previous index preserved");
            result = _snapshot with { Progress = null, Restoring = false, Error = error.Message, Finished = ScanTime() };
            outcome = ScanOutcome.Failed;
        }
        lock (_work)
        {
            // A restore cannot satisfy a rescan, and a scan in flight may predate an overlay write.
            _scan = _afterScan;
            _afterScan = null;
            _snapshot = _scan == null ? result : StartingScan(result);
            job.Finish(outcome);
            if (_scan != null && _reschedule.CurrentCount == 0) _reschedule.Release();
        }
        if (outcome == ScanOutcome.Scanned) ScheduleMetadata(null, false, false, automatic: true);
    }

    internal async Task<JsonObject> RescanAsync()
    {
        if (await RequestScan() == ScanOutcome.Failed)
            throw new ApiError(503, "Mounted scan failed; previous index preserved. See scan status.");
        return Status();
    }

    internal async Task<JsonObject> CancelScanAsync()
    {
        Task? pending;
        lock (_work)
        {
            _ = Sources;
            _scan?.Cancellation.Cancel();
            pending = _scan?.Completion.Task;
        }
        if (pending != null) await pending;
        return Status();
    }

    internal async Task RefreshEsdeOverlayAsync(CancellationToken ct)
    {
        if (await RequestScan(afterCurrent: true).WaitAsync(ct) != ScanOutcome.Scanned)
            throw new ApiError(503, "Mounted scan failed; previous index preserved. See scan status.");
    }

    internal JsonObject UpdateSettings(bool? automatic, int? seconds)
    {
        _ = Sources;
        if ((automatic == null && seconds == null) || seconds is < 0 or > 86400)
            throw new ApiError(400, "Invalid mounted library settings");
        if (seconds == 0) automatic ??= false;
        LoadSettings(_stopping);
        // A write can wait behind reconciliation. Keep cancellation available in the meantime.
        lock (_settingsWrite)
        {
            using var connection = Db.Open();
            _settings = connection.QuerySingle<MountedLibrarySettingRow>("""
                UPDATE mounted_library_settings
                SET automatic_metadata = coalesce(@Automatic, automatic_metadata),
                    scan_interval_seconds = coalesce(@Seconds, scan_interval_seconds), updated_at = @Now
                WHERE id = 1 RETURNING *
                """, new { Automatic = automatic, Seconds = seconds, Now = Api.Now() });
        }
        if (seconds != null)
            lock (_work)
                if (_reschedule.CurrentCount == 0) _reschedule.Release();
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
        if (scan.Progress is { } progress)
        {
            var details = new JsonObject { ["phase"] = progress.Phase };
            if (progress.Processed != null) details["processed"] = progress.Processed;
            if (progress.Total != null) details["total"] = progress.Total;
            status["scanProgress"] = details;
            if (scan.Restoring) status["restoring"] = true;
        }
        if (scan.Error != null) status["error"] = scan.Error;
        if (scan.Started != null) status["lastScanStartedAt"] = scan.Started;
        if (scan.Finished != null) status["lastScanFinishedAt"] = scan.Finished;
        if (scan.Success != null) status["lastSuccessfulScanAt"] = scan.Success;
        return status;
    }
}
