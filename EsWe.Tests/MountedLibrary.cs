namespace EsWe.Tests;

public sealed class MountedLibrary
{
    private const string ReadOnly = "Mounted ROMs are read-only and cannot be deleted.";
    private const string Changed = "Mounted file changed; rescan the mounted library before loading";
    private const string Unavailable = "Mounted source unavailable or unsafe; rescan required";

    [Fact]
    public async Task DisabledMountDoesNotExposeManagementOrApplyMetadataToUploads()
    {
        await using var site = new TestSite();
        await site.StartAsync();
        using var http = site.Client();
        const string disabled = "Mounted library is not enabled";
        await http.Error("GET", "mounted-library", 404, disabled);
        await http.Error("GET", "mounted-library/hidden", 404, disabled);
        await http.Error("PATCH", "mounted-library", 404, disabled, new { automaticMetadata = true });
        await http.Error("POST", "mounted-library", 404, disabled);
        using var other = site.Client("other");
        await other.Error("PATCH", "mounted-library", 404, disabled, new { scanIntervalSeconds = 1 });
        await other.Error("POST", "mounted-library", 404, disabled);
        await other.Error("POST", "mounted-library/cancel", 404, disabled);
        await http.Error("POST", "mounted-library/hidden/missing/restore", 404, disabled);
        var rom = "roms/" + (await http.UploadRom()).Text("id");
        const string mountedOnly = "This metadata endpoint requires a mounted ROM";
        await http.Error("GET", rom + "/match?query=Pulse", 400, mountedOnly);
        await http.Error("POST", rom + "/retry-artwork", 400, mountedOnly);
        await http.Error("POST", rom + "/identify", 400, "This identification endpoint requires a mounted ROM",
            new { name = "Pulse" });
    }

    [Theory]
    [InlineData(null, null, 0)]
    [InlineData("173", null, 173)]
    [InlineData("173", "300", 300)]
    public async Task FreshLibrarySeedsManualScansUnlessProvisioned(string? legacy, string? configured, int expected)
    {
        await using var site = new TestSite(legacy: false, mounted: true);
        site.Settings.Remove("SHARED_ROM_SCAN_INTERVAL");
        site.Settings.Remove("SHARED_ROM_METADATA_ENABLED");
        if (legacy != null) site.Settings["SHARED_ROM_SCAN_INTERVAL"] = legacy;
        if (configured != null) site.EsWeSettings["SharedRomScanInterval"] = configured;
        site.Source("bios/Odyssey2/O2ROM.BIN", [1]);
        await site.StartAsync();
        using var admin = site.Client(null);
        await admin.Api("POST", "auth/register", Form(("username", "Admin"), ("password", "fixture")));
        var startup = await WaitForStatusAsync(admin, status => status.TryGetProperty("lastSuccessfulScanAt", out _));
        Assert.Equal(1, startup.GetProperty("biosCount").GetInt32());
        Assert.True(startup.GetProperty("networkAllowed").GetBoolean());
        startup.GetProperty("settings").Is(new { automaticMetadata = expected > 0, scanIntervalSeconds = expected });
        Assert.Equal(expected > 0, startup.GetProperty("automaticMetadataEnabled").GetBoolean());
        Assert.Equal((long)expected, site.Sql("SELECT scan_interval_seconds FROM mounted_library_settings WHERE id=1"));
    }

    private static async Task<JsonElement> WaitForStatusAsync(HttpClient http, Func<JsonElement, bool> ready)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var status = await http.Get("mounted-library");
            if (ready(status)) return status;
            await Task.Delay(25, timeout.Token);
        }
    }

    [Theory]
    [InlineData("shared")]
    [InlineData("other")]
    public async Task OnlyAdminsCanRescanOrChangeTheInterval(string account)
    {
        await using var site = new TestSite(mounted: true);
        var startup = await site.StartIndexedAsync();
        site.Source("roms/nes/New.nes", [1]);
        using var reader = site.Client(account);
        await reader.Error("POST", "mounted-library", 403, "Forbidden");
        await reader.Error("POST", "mounted-library/cancel", 403, "Forbidden");
        await reader.Error("PATCH", "mounted-library", 403, "Forbidden", new { scanIntervalSeconds = 1 });
        await reader.Error("PATCH", "mounted-library", 403, "Forbidden",
            new { automaticMetadata = true, scanIntervalSeconds = 1 });
        (await reader.Get("mounted-library")).Is(startup);
        var metadata = await reader.Api("PATCH", "mounted-library", new { automaticMetadata = true });
        metadata.GetProperty("settings").Is(new { automaticMetadata = true, scanIntervalSeconds = 0 });
        Assert.False(metadata.GetProperty("automaticMetadataEnabled").GetBoolean());
        using var admin = site.Client();
        var manual = await admin.Api("POST", "mounted-library");
        Assert.Equal(1, manual.GetProperty("indexed").GetInt32());
        Assert.Equal("New.nes", (await reader.Get("roms")).GetProperty("roms").Single().Text("fileName"));
    }

    [Fact]
    public async Task DisablingTheTimerWhileItsDeadlinePassesStopsRescansAndSurvivesRestart()
    {
        await using var site = new TestSite(mounted: true);
        await site.StartIndexedAsync();
        using var admin = site.Client();
        site.Source("roms/nes/Scheduled.nes", [1]);
        var enabled = await admin.Api("PATCH", "mounted-library", new { automaticMetadata = true, scanIntervalSeconds = 1 });
        enabled.GetProperty("settings").Is(new { automaticMetadata = true, scanIntervalSeconds = 1 });
        var timed = await WaitForStatusAsync(admin, status =>
            !status.GetProperty("running").GetBoolean() && status.GetProperty("indexed").GetInt32() == 1);

        // Hold the settings write across the next deadline so the worker must discard a stale timeout.
        using var db = site.CreateConnection();
        db.Open();
        using var barrier = db.BeginTransaction(deferred: false);
        var disable = admin.Api("PATCH", "mounted-library", new { scanIntervalSeconds = 0 });
        await Task.Delay(1300);
        Assert.False(disable.IsCompleted);
        barrier.Rollback();
        var disabled = await disable;
        disabled.GetProperty("settings").Is(new { automaticMetadata = false, scanIntervalSeconds = 0 });
        site.Source("roms/nes/Restart.nes", [2]);
        await Task.Delay(1300);
        var idle = await admin.Get("mounted-library");
        Assert.Equal(timed.Text("lastScanStartedAt"), idle.Text("lastScanStartedAt"));
        Assert.Equal(1, idle.GetProperty("indexed").GetInt32());

        await site.StopAsync();
        site.EsWeSettings["SharedRomScanInterval"] = "300";
        var restarted = await site.StartIndexedAsync();
        restarted.GetProperty("settings").Is(disabled.GetProperty("settings"));
        Assert.Equal(1, restarted.GetProperty("indexed").GetInt32());
        using var owner = site.Client();
        var refreshed = await owner.Api("POST", "mounted-library");
        Assert.Equal(2, refreshed.GetProperty("indexed").GetInt32());
        var explicitChoice = new { automaticMetadata = true, scanIntervalSeconds = 0 };
        (await owner.Api("PATCH", "mounted-library", explicitChoice)).GetProperty("settings").Is(explicitChoice);
    }

    [Fact]
    public async Task CancelingAScanWaitingForSQLitePreservesTheIndexAndReleasesCoalescedRequests()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/Original.nes", [1]);
        var initial = await site.StartIndexedAsync();
        using var admin = site.Client();
        using var other = site.Client("other");
        var original = await other.Get("roms");
        await admin.Api("PATCH", "mounted-library", new { automaticMetadata = true, scanIntervalSeconds = 300 });
        site.Source("roms/nes/New.nes", [2]);
        site.Source("bios/Odyssey2/O2ROM.BIN", [3]);
        using var db = site.CreateConnection();
        db.Open();
        using var barrier = db.BeginTransaction(deferred: false);
        var manual = admin.Api("POST", "mounted-library");
        var running = await WaitForStatusAsync(admin, status =>
            status.TryGetProperty("scanProgress", out var progress) && progress.Text("phase") == "saving");
        Assert.True(running.GetProperty("running").GetBoolean());
        running.GetProperty("scanProgress").Is(new { phase = "saving" });
        var joined = admin.Api("POST", "mounted-library");
        await other.Error("POST", "mounted-library/cancel", 403, "Forbidden");
        var disable = admin.Api("PATCH", "mounted-library", new { scanIntervalSeconds = 0 });
        await Task.Delay(100);
        Assert.False(disable.IsCompleted);
        Assert.True((await other.Get("mounted-library")).GetProperty("running").GetBoolean());
        var canceled = await admin.Api("POST", "mounted-library/cancel").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(canceled.GetProperty("running").GetBoolean());
        Assert.False(canceled.TryGetProperty("scanProgress", out _));
        Assert.False(canceled.TryGetProperty("error", out _));
        Assert.Equal(initial.Text("lastSuccessfulScanAt"), canceled.Text("lastSuccessfulScanAt"));
        Assert.True(canceled.Timestamp("lastScanFinishedAt") >= running.Timestamp("lastScanStartedAt"));
        Assert.Equal(0, canceled.GetProperty("biosCount").GetInt32());
        (await manual).Is(canceled);
        (await joined).Is(canceled);
        (await admin.Api("POST", "mounted-library/cancel")).Is(canceled);
        (await other.Get("roms")).Is(original);

        barrier.Rollback();
        (await disable).GetProperty("settings").Is(new { automaticMetadata = false, scanIntervalSeconds = 0 });
        var retry = await admin.Api("POST", "mounted-library");
        Assert.False(retry.TryGetProperty("scanProgress", out _));
        Assert.Equal(2, retry.GetProperty("indexed").GetInt32());
        Assert.Equal(1, retry.GetProperty("biosCount").GetInt32());
        site.Source("roms/nes/Scheduled.nes", [4]);
        await admin.Api("PATCH", "mounted-library", new { scanIntervalSeconds = 1 });
        await WaitForStatusAsync(admin, status => status.GetProperty("indexed").GetInt32() == 3);
    }

    private static async Task<JsonElement> SeedIndexAsync(TestSite site)
    {
        site.Source("roms/nes/Existing.nes", Cartridge());
        await site.StartIndexedAsync();
        using var owner = site.Client();
        var original = (await owner.Get("roms")).GetProperty("roms").Single();
        await owner.Api("PATCH", "mounted-library", new { scanIntervalSeconds = 300 });
        await site.StopAsync();
        site.Source("roms/nes/New.nes", [2]);
        return original;
    }

    [Fact]
    public async Task KestrelServesLoginAndExistingIndexWhileScheduledStartupScanIsBlocked()
    {
        await using var site = new TestSite(mounted: true);
        var original = await SeedIndexAsync(site);
        site.Source("bios/Odyssey2/O2ROM.BIN", [3]);
        var before = site.SourceSnapshot();
        site.Settings["SHARED_ROM_SCAN_INTERVAL"] = "3600";
        // A fresh session avoids renewal writes while the fixture holds SQLite's writer lock.
        site.Sql("""
            UPDATE sessions SET last_activity_at=unixepoch('now')*1000, expires_at=unixepoch('now','+2 days')*1000
            WHERE user_id='owner';
            UPDATE mounted_library_settings SET automatic_metadata=1 WHERE id=1;
            """);
        using var db = site.CreateConnection();
        db.Open();
        using var barrier = db.BeginTransaction(deferred: false);
        await site.StartAsync();
        var running = await site.WaitForInitialScanAsync(running: true);
        running.GetProperty("settings").Is(new { automaticMetadata = true, scanIntervalSeconds = 300 });
        Assert.False(running.GetProperty("automaticMetadataEnabled").GetBoolean());
        Assert.False(running.TryGetProperty("lastScanFinishedAt", out _));
        Assert.Equal(1, running.GetProperty("indexed").GetInt32());

        using var guest = site.Client(null);
        using var health = await guest.Request("GET", "health");
        JsonElement.Parse(await health.Content.ReadAsByteArrayAsync()).Is(new { status = "ok" });
        using var login = await guest.Request("GET", "login");
        Assert.Equal("text/html", login.Content.Headers.ContentType?.MediaType);
        Assert.Contains("id=\"root\"", await login.Content.ReadAsStringAsync());
        var form = await guest.Page("/login");
        Assert.Equal("login", form.Text("formType"));
        form.GetProperty("mountedLibrary").Is(null);

        using var owner = site.Client();
        (await owner.Get("users/current")).Is(new { id = "owner", username = "Player", libraryMode = 0 });
        var page = await owner.Page("/library/roms");
        page.GetProperty("roms").Single().Is(original);
        Assert.True(page.GetProperty("mountedLibrary").GetProperty("running").GetBoolean());
        await owner.Bytes(FileUrl(original.Text("fileId")), Cartridge());

        barrier.Rollback();
        var complete = await site.WaitForInitialScanAsync();
        Assert.Equal(running.Timestamp("lastScanStartedAt"), complete.Timestamp("lastScanStartedAt"));
        Assert.Equal(complete.Timestamp("lastScanFinishedAt"), complete.Timestamp("lastSuccessfulScanAt"));
        Assert.Equal(2, complete.GetProperty("indexed").GetInt32());
        Assert.Equal(1, complete.GetProperty("biosCount").GetInt32());
        var games = await owner.Get("roms");
        games.Rom("Existing.nes").Is(original);
        Assert.Equal("disabled", games.Rom("New.nes").GetProperty("mountedSource").Text("metadata"));
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task FailedInitialScanKeepsPreviousIndexAndAllowsManualRetry()
    {
        await using var site = new TestSite(mounted: true);
        var original = await SeedIndexAsync(site);
        File.Delete(Path.Combine(site.Sources, "roms/nes/Existing.nes"));
        // Fail after discovering the new ROM, when reconciliation marks the old one unavailable.
        site.Sql("""
            CREATE TRIGGER reject_reconciliation BEFORE UPDATE OF mounted_source ON roms
            BEGIN SELECT RAISE(ABORT, 'fixture rejected reconciliation'); END;
            """);
        await site.StartAsync();
        var failed = await site.WaitForInitialScanAsync();
        Assert.Contains("fixture rejected reconciliation", failed.Text("error"));
        Assert.False(failed.TryGetProperty("lastSuccessfulScanAt", out _));
        using var owner = site.Client();
        (await owner.Get("roms")).GetProperty("roms").Single().Is(original);

        site.Sql("DROP TRIGGER reject_reconciliation");
        var retry = await owner.Api("POST", "mounted-library");
        Assert.False(retry.GetProperty("running").GetBoolean());
        Assert.False(retry.TryGetProperty("error", out _));
        Assert.True(retry.Timestamp("lastSuccessfulScanAt") >= failed.Timestamp("lastScanFinishedAt"));
        Assert.Equal(1, retry.GetProperty("unavailable").GetInt32());
        Assert.Equal("New.nes", (await owner.Get("roms")).GetProperty("roms").Single().Text("fileName"));
    }

    [Fact]
    public async Task ImmutableAliasesAndBiosesAreIndexedRegardlessOfUiAndSettingsSurviveRestart()
    {
        await using var site = new TestSite(mounted: true);
        const string relative = "famicom/Nested/雪 & Hero.NES";
        site.Source("roms/" + relative, Cartridge());
        site.Source("roms/SFC/Station.sfc", [2]);
        site.Source("roms/ps1/Unsupported.cue", [3]);
        site.Source("roms/ignored/Unknown.nes", [4]);
        site.Source("bios/Odyssey2/nested/O2ROM.BIN", [5, 6]);
        site.Source("bios/fds/DISKSYS.ROM", "not firmware"u8.ToArray());
        site.Source("bios/private.txt", [7]);
        var before = site.SourceSnapshot();
        var scan = await site.StartIndexedAsync();
        using var owner = site.Client();
        using var guest = site.Client("other");
        Assert.False(scan.GetProperty("running").GetBoolean());
        Assert.Equal(3, scan.GetProperty("indexed").GetInt32());
        Assert.Equal(1, scan.GetProperty("unsupported").GetInt32());
        Assert.Equal(1, scan.GetProperty("biosCount").GetInt32());
        Assert.Equal(0, scan.GetProperty("unavailable").GetInt32());
        Assert.True(scan.Timestamp("lastScanStartedAt") <= scan.Timestamp("lastSuccessfulScanAt"));
        Assert.Contains(scan.GetProperty("warnings").EnumerateArray(), warning => warning.GetString()!.Contains("checksum"));
        scan.GetProperty("platforms").Is(new[]
        {
            new { indexed = 1, platform = "nes", unsupported = 0 },
            new { indexed = 1, platform = "psx", unsupported = 1 },
            new { indexed = 1, platform = "snes", unsupported = 0 }
        });
        scan.GetProperty("metadata").Is(new { running = false, processed = 0, total = 0, errors = 0 });
        var games = await guest.Get("roms");
        var rom = games.Rom("Nested/雪 & Hero.NES");
        var id = rom.Text("id");
        Assert.Equal("nes", rom.Text("platform"));
        rom.GetProperty("userId").Is(null);
        Assert.Equal("mounted/roms/" + Digest(Encoding.UTF8.GetBytes(relative)), rom.Text("fileId"));
        var source = rom.GetProperty("mountedSource");
        Assert.Equal(relative, source.Text("path"));
        Assert.True(source.GetProperty("available").GetBoolean());
        Assert.Equal("disabled", source.Text("metadata"));
        Assert.Matches("^[0-9a-f]{64}$", source.Text("revision"));
        await guest.Bytes(FileUrl(rom.Text("fileId")), Cartridge(), "application/octet-stream");
        var unsupported = games.Rom("Unsupported.cue");
        var reason = unsupported.GetProperty("mountedSource").Text("unsupportedReason");
        Assert.Contains("not supported", reason);
        await guest.Error("POST", "launch_records", 422, reason,
            Form(("rom", unsupported.Text("id")), ("core", "pcsx_rearmed")));
        var preference = await guest.Get("preference");
        var platforms = preference.GetProperty("emulator").GetProperty("platform");
        var bios = platforms.GetProperty("odyssey2").GetProperty("bioses").Single();
        bios.Is(new { fileId = "mounted/bios/" + Digest("Odyssey2/nested/O2ROM.BIN"u8.ToArray()), fileName = "o2rom.bin", mounted = true });
        Assert.Empty(platforms.GetProperty("fds").GetProperty("bioses").EnumerateArray());
        await guest.Bytes(FileUrl(bios.Text("fileId")), [5, 6]);
        await guest.Error("DELETE", "preference/bioses?platform=odyssey2&file_name=o2rom.bin", 403,
            "Mounted BIOS files are read-only");
        await guest.Error("GET", FileUrl("mounted/bios/" + Digest("private.txt"u8.ToArray())), 404, "File not found");
        await owner.Api("POST", "preference", new { ui = new { platforms = new[] { "nes" } } });
        Assert.Equal(id, (await owner.Get("roms")).GetProperty("roms").Single().Text("id"));

        await owner.Invalid("PATCH", "mounted-library", new { scanIntervalSeconds = -1 }, "scanIntervalSeconds");
        await owner.Invalid("PATCH", "mounted-library", new { scanIntervalSeconds = 86401 }, "scanIntervalSeconds");
        await owner.Invalid("PATCH", "mounted-library", new { automaticMetadata = "yes" }, "automaticMetadata");
        await owner.Invalid("PATCH", "mounted-library", new { extra = 5 });
        var settings = new { automaticMetadata = true, scanIntervalSeconds = 300 };
        var changed = await owner.Api("PATCH", "mounted-library", settings);
        changed.GetProperty("settings").Is(settings);
        Assert.False(changed.GetProperty("networkAllowed").GetBoolean());
        Assert.False(changed.GetProperty("automaticMetadataEnabled").GetBoolean());
        (await owner.Get("mounted-library")).GetProperty("platforms").Is(scan.GetProperty("platforms"));
        await site.StopAsync();
        site.Settings["SHARED_LIBRARY_ONLY"] = "true";
        await site.StartIndexedAsync();
        using var restarted = site.Client();
        (await restarted.Get("mounted-library")).GetProperty("settings").Is(settings);
        await restarted.Error("POST", "roms", 403, "You are using a shared library and cannot modify its contents.",
            Upload("extra.nes", [4]));
        (await restarted.Get($"roms/{id}")).GetProperty("mountedSource").Is(source);
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task LegacyHiddenRowsCanOnlyBeRestoredByAdminAndMixedDeletionIsAtomic()
    {
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/Existing.nes", Cartridge());
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var owner = site.Client();
        using var other = site.Client("other");
        var mounted = (await owner.Get("roms")).Rom("Existing.nes");
        var id = mounted.Text("id");
        var upload = (await owner.UploadRom()).Text("id");
        var file = FileUrl(mounted.Text("fileId"));
        var restore = $"mounted-library/hidden/{id}/restore";
        await other.Api("PATCH", $"roms/{id}", Form(("gameName", "Repaired")));
        await other.Api("POST", "favorites", new { romId = id });
        await owner.Error("DELETE", $"roms?ids={upload},{id}", 403, ReadOnly);
        await other.Error("DELETE", $"roms/{id}", 403, ReadOnly);
        Assert.Equal(upload, (await owner.Get($"roms/{upload}")).Text("id"));
        // Hiding was possible in historical versions; current clients must not delete a mount.
        site.Sql("UPDATE roms SET status=0 WHERE id=$id", ("$id", id));
        await owner.Api("POST", "mounted-library");
        await owner.Error("GET", $"roms/{id}", 404, "ROM not found");
        await owner.Error("GET", file, 404, "File not found");
        await other.Error("GET", "mounted-library/hidden", 403, "Forbidden");
        await other.Error("POST", restore, 403, "Forbidden");
        (await owner.Get("mounted-library/hidden")).Single().Is(new
        {
            id,
            fileName = "Existing.nes",
            gameName = "Repaired",
            available = true,
            platform = "nes"
        });
        (await owner.Api("POST", restore)).Is(new { id });
        await owner.Error("POST", restore, 404, "Hidden mounted ROM not found");
        Assert.Empty((await owner.Get("mounted-library/hidden")).EnumerateArray());
        Assert.Equal("Repaired", (await owner.Get($"roms/{id}")).Text("gameName"));
        Assert.Equal(1, (await other.Get($"roms/{id}")).GetProperty("isFavorite").GetInt32());
        await owner.Bytes(file, Cartridge());
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task ChangedDetachedAndReconciledMediaHaveDifferentStatusesAndFailedScanPreservesIndex()
    {
        await using var site = new TestSite(mounted: true);
        var path = site.Source("roms/nes/Existing.nes", [1]);
        await site.StartIndexedAsync();
        using var owner = site.Client();
        var game = (await owner.Get("roms")).GetProperty("roms").Single();
        var id = game.Text("id");
        var content = $"roms/{id}/content";
        File.WriteAllBytes(path, [2, 3]);
        await owner.Error("GET", content, 409, Changed);
        await owner.Api("POST", "mounted-library");
        await owner.Bytes(content, [2, 3]);
        Assert.NotEqual(game.GetProperty("mountedSource").Text("revision"),
            (await owner.Get($"roms/{id}")).GetProperty("mountedSource").Text("revision"));
        var root = site.Settings["SHARED_ROM_DIRECTORY"];
        Directory.Move(root, root + ".offline");
        await owner.Error("GET", content, 503, Unavailable);
        await owner.Error("POST", "mounted-library", 503, "Mounted scan failed; previous index preserved. See scan status.");
        Assert.Equal(id, (await owner.Get("roms")).GetProperty("roms").Single().Text("id"));
        Directory.Move(root + ".offline", root);
        File.Delete(path);
        var missing = await owner.Api("POST", "mounted-library");
        Assert.Equal(1, missing.GetProperty("unavailable").GetInt32());
        Assert.Equal(0, missing.GetProperty("indexed").GetInt32());
        await owner.Error("GET", content, 404, "ROM not found");
        File.WriteAllBytes(path, [4, 5, 6]);
        await owner.Api("POST", "mounted-library");
        await owner.Bytes(content, [4, 5, 6]);
        Assert.Equal(1L, site.Sql("SELECT count(*) FROM roms"));
    }
}
