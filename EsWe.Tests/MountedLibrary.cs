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
        await http.Error("POST", "mounted-library/hidden/missing/restore", 404, disabled);
        var rom = "roms/" + (await http.UploadRom()).Text("id");
        const string mountedOnly = "This metadata endpoint requires a mounted ROM";
        await http.Error("GET", rom + "/match?query=Pulse", 400, mountedOnly);
        await http.Error("POST", rom + "/retry-artwork", 400, mountedOnly);
        await http.Error("POST", rom + "/identify", 400, "This identification endpoint requires a mounted ROM",
            new { name = "Pulse" });
    }

    private static async Task<JsonElement> SeedIndexAsync(TestSite site)
    {
        site.Source("roms/nes/Existing.nes", Cartridge());
        await site.StartIndexedAsync();
        using var owner = site.Client();
        var original = (await owner.Get("roms")).GetProperty("roms").Single();
        await site.StopAsync();
        site.Source("roms/nes/New.nes", [2]);
        return original;
    }

    [Fact]
    public async Task KestrelServesLoginAndExistingIndexWhileInitialScanIsBlockedEvenWithIntervalZero()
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
        running.GetProperty("settings").Is(new { automaticMetadata = true, scanIntervalSeconds = 0 });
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
        var settings = new { automaticMetadata = true, scanIntervalSeconds = 173 };
        var changed = await guest.Api("PATCH", "mounted-library", settings);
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
