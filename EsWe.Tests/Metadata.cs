using System.Collections.Concurrent;
using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace EsWe.Tests;

public sealed class Metadata
{
    private const string Platform = "Nintendo - Nintendo Entertainment System";
    private const string Title = "Signal Runner (World)";
    private const string Candidate = "e14390f2f30aed0f9203e636b98f0f7f4becb9b9a6b1b2e245f5ddf65b66cf18";
    private const string Md5 = "a7b4178140c10e73a48b00f9149a6c87";
    // One RARCHDB MessagePack record: Signal Runner (World), Test Foundry, 1996.
    private const string Catalog = "UkFSQ0hEQgAAAAAAAAAAU4OkbmFtZbVTaWduYWwgUnVubmVyIChXb3JsZCmpZGV2ZWxvcGVyrFRlc3QgRm91bmRyeatyZWxlYXNleWVhcs0HzMCBpWNvdW50zQAB";

    [Fact]
    public async Task ServerPolicyCapsAllManualAndBackgroundRequestsWithoutChangingAnIndex()
    {
        const string message = "Mounted metadata network access is disabled by server policy";
        await using var site = new TestSite(mounted: true);
        site.Source("roms/nes/Pulse.nes", Cartridge());
        await site.StartIndexedAsync();
        using var http = site.Client();
        var original = (await http.Get("roms")).GetProperty("roms").Single();
        var path = $"roms/{original.Text("id")}";
        var choice = new { candidateId = Candidate, snapshot = new string('a', 64) };
        await http.Invalid("POST", "mounted-library/metadata", new { platform = "unknown" }, "platform");
        await http.Invalid("POST", "mounted-library/artwork", new { retryArtwork = false });
        await http.Invalid("GET", path + "/match?query=%20%20", field: "query");
        await http.Invalid("POST", path + "/match", new { candidateId = "unknown", choice.snapshot }, "candidateId");
        await http.Invalid("POST", path + "/match", new { choice.candidateId, choice.snapshot, intent = "invalid" }, "intent");
        await http.Invalid("POST", path + "/identify", new { launchboxId = 0 }, "launchboxId");
        await http.Error("POST", "mounted-library/metadata", 403, message, new { retryArtwork = true });
        await http.Error("POST", "mounted-library/artwork", 403, message, new { platform = "nes" });
        await http.Error("POST", path + "/identify", 403, message, new { name = "Pulse" });
        var denied = new { code = "metadata-policy", message };
        (await http.Api("GET", path + "/match?query=Pulse", status: 403)).Is(denied);
        (await http.Api("POST", path + "/match", choice, 403)).Is(denied);
        (await http.Api("POST", path + "/retry-artwork", status: 403)).Is(denied);
        (await http.Get(path)).Is(original);
    }

    [Fact]
    public async Task ExtendedMountsUseTheirOwnCatalogOnlyOnRequestAndNeverSendUnrecognizedPlatformsToMsleuth()
    {
        using var certificate = ProviderNetwork.LocalCertificate();
        await using var provider = new LoopbackProvider(certificate);
        var requests = new ConcurrentQueue<string>();
        provider.App.MapGet("/libretro/libretro-database/90601bff67dba7057381292f17e08ed2cecbd6dc/rdb/{file}", (string file) =>
        {
            requests.Enqueue(file);
            return Results.Bytes(Convert.FromBase64String(Catalog), "application/octet-stream");
        });
        provider.App.MapPost("/api/v1/metadata/{operation}", (string operation) =>
        {
            requests.Enqueue(operation);
            return Results.NotFound();
        });
        await provider.App.StartAsync();
        await using var site = new TestSite(mounted: true) { ProviderCertificate = certificate.RawData };
        site.Settings["SHARED_ROM_METADATA_ENABLED"] = "true";
        site.Settings["MSLEUTH_HOST"] = provider.Origin + "/";
        site.Source("roms/SuperGrafx/Card.pce", [1]);
        site.Source("roms/tg-cd/Disc.chd", [2]);
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var http = site.Client();
        var batch = await http.Api("POST", "mounted-library/metadata", new { });
        Assert.Equal(0, batch.GetProperty("metadata").GetProperty("total").GetInt32());
        Assert.Empty(requests);
        foreach (var platform in new[] { "supergrafx", "pcenginecd" })
        {
            var game = (await http.Page($"/library/platform/{platform}")).GetProperty("roms").Single();
            var path = $"roms/{game.Text("id")}";
            var denied = await http.Api("POST", path + "/identify", new { name = "Signal" }, 422);
            Assert.Equal("metadata-unsupported", denied.Text("code"));
            await http.Api("POST", "mounted-library/metadata", new { platform }, 422);
            var search = await http.Get(path + "/match?query=signal");
            Assert.Equal(Title, search.GetProperty("candidates").Single().Text("name"));
        }
        Assert.Equal(["NEC - PC Engine SuperGrafx.rdb", "NEC - PC Engine CD - TurboGrafx-CD.rdb"], requests.ToArray());
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task JobsIdentifyZipPayloadAndSeparateProviderMatchesFromCoverRepairAndManualEdits()
    {
        using var certificate = ProviderNetwork.LocalCertificate();
        await using var provider = new LoopbackProvider(certificate);
        var lookups = new ConcurrentQueue<JsonElement>();
        var artwork = new ConcurrentQueue<string>();
        var version = 0;
        var metadata = new
        {
            launchbox = new
            {
                databaseId = 77,
                name = "Beacon",
                developer = "Harbor",
                overview = "A fixture for the gallery",
                genres = "Puzzle;Music",
                maxPlayers = 2,
                releaseDate = "1990-04-19"
            },
            libretro = new { id = "first", name = "Beacon", platform = Platform, md5 = Md5 }
        };
        provider.App.MapPost("/api/v1/metadata/identify", (JsonElement body) =>
        {
            lookups.Enqueue(body);
            return Results.Json(new[] { metadata });
        });
        provider.App.MapPost("/api/v1/metadata/query", (JsonElement body) =>
        {
            lookups.Enqueue(body);
            return Results.Json(new[] { metadata });
        });
        provider.App.MapGet("/libretro/libretro-database/90601bff67dba7057381292f17e08ed2cecbd6dc/rdb/{file}",
            (string file) => file == Platform + ".rdb"
                ? Results.Bytes(Convert.FromBase64String(Catalog), "application/octet-stream") : Results.NotFound());
        provider.App.MapGet("/{**path}", (HttpRequest request) =>
        {
            var path = request.Path.Value!;
            artwork.Enqueue(path);
            if (version == 0 || !path.StartsWith($"/{Platform}/Named_Boxarts/", StringComparison.Ordinal))
                return Results.NotFound();
            return Results.Bytes([.. Png, (byte)version], "image/png");
        });
        await provider.App.StartAsync();
        await using var site = new TestSite(mounted: true) { ProviderCertificate = certificate.RawData };
        site.Settings["SHARED_ROM_METADATA_ENABLED"] = "true";
        site.Settings["MSLEUTH_HOST"] = provider.Origin + "/";
        site.Source("roms/nes/Unlabelled.zip", ZippedCartridge("./Nested/Pulse.nes", "./.hidden/Ignore.nes", "./__MACOSX/Ignore.nes"));
        var before = site.SourceSnapshot();
        await site.StartIndexedAsync();
        using var http = site.Client();
        var id = (await http.Get("roms")).GetProperty("roms").Single().Text("id");
        var rom = $"roms/{id}";
        var match = rom + "/match";
        (await http.Api("POST", rom + "/retry-artwork")).Is(new { artwork = "no-title" });
        site.Sql("""
            UPDATE roms SET mounted_source=json_set(mounted_source,'$.identification',
                json_object('version',1,'revision',json_extract(mounted_source,'$.revision'),
                            'mode','ambiguous','error','Invalid mounted source path'))
            WHERE id=$id
            """, ("$id", id));
        await RunJob(http, site, "metadata");
        Assert.Single(lookups).Is(new { platform = "nes", files = new[] { new { name = "Pulse.nes", md5 = Md5 } } });
        var enriched = await http.Get(rom);
        var source = enriched.GetProperty("mountedSource");
        Assert.Equal("ready", source.Text("metadata"));
        Assert.Equal("matched", source.Text("metadataOutcome"));
        Assert.Equal("missing", source.Text("artwork"));
        Assert.Equal("Beacon", enriched.Text("gameName"));
        Assert.Equal("Puzzle,Music", enriched.Text("gameGenres"));
        Assert.Equal("1990-04-19T00:00:00.000Z", enriched.Text("gameReleaseDate"));
        enriched.GetProperty("rawGameMetadata").Is(metadata);
        var identification = source.GetProperty("identification");
        Assert.Equal("zip-entry", identification.Text("mode"));
        Assert.Equal("content", identification.Text("confidence"));
        Assert.Equal("./Nested/Pulse.nes", identification.Text("payloadName"));
        Assert.Equal(Md5, identification.Text("md5"));
        Assert.Contains($"/{Platform}/Named_Boxarts/Beacon.png", artwork);
        Assert.Contains(artwork, path => path.StartsWith("/gh/libretro-thumbnails/", StringComparison.Ordinal));

        version = 1;
        await RunJob(http, site, "artwork");
        var firstCover = (await http.Get(rom)).Text("gameBoxartFileIds");
        Assert.StartsWith($"metadata/{id}/{source.Text("revision")}-", firstCover);
        await http.Bytes(FileUrl(firstCover), [.. Png, 1], "image/png");
        version = 2;
        (await http.Api("POST", rom + "/retry-artwork")).Is(new { artwork = "ready" });
        var refreshed = await http.Get(rom);
        var newCover = refreshed.Text("gameBoxartFileIds");
        Assert.NotEqual(firstCover, newCover);
        await http.Bytes(FileUrl(newCover), [.. Png, 2], "image/png");
        await http.Error("GET", FileUrl(firstCover), 404, "File not found");
        refreshed.GetProperty("mountedSource").GetProperty("identification").Is(identification);
        Assert.Single(lookups);

        site.Sql("UPDATE roms SET mounted_source=json_set(mounted_source, '$.identification.version', 1) WHERE id=$id",
            ("$id", id));
        var identified = await http.Api("POST", rom + "/identify", new { launchboxId = 77 });
        identified.GetProperty("mountedSource").GetProperty("identification").GetProperty("hashedAt")
            .Is(identification.GetProperty("hashedAt"));
        Assert.Equal(77, identified.GetProperty("launchboxGameId").GetInt32());
        Assert.Equal("manual", identified.GetProperty("mountedSource").Text("metadata"));
        lookups.Last().Is(new { conditions = new[] { new { launchboxId = 77 } } });
        var search = await http.Get(match + "?query=signal");
        search.Fields("candidates", "snapshot");
        var snapshot = search.Text("snapshot");
        Assert.Matches("^[a-f0-9]{64}$", snapshot);
        search.GetProperty("candidates").Single().Is(new { id = Candidate, name = Title, year = 1996 });
        var invalid = await http.Api("POST", match, new { candidateId = new string('0', 64), snapshot }, 409);
        invalid.Is(new { code = "invalid-candidate", message = "That game is not in this platform catalog" });
        await http.Api("PATCH", rom, Form(("gameDeveloper", "Personal correction")));
        var stale = await http.Api("POST", match, new { candidateId = Candidate, snapshot }, 409);
        stale.Is(new { code = "metadata-stale", message = "The game changed; reload or search again. The newer edit was preserved" });
        foreach (var intent in new[] { "cover", "match" })
        {
            snapshot = (await http.Get(match + "?query=Signal")).Text("snapshot");
            var selected = await http.Api("POST", match, new { candidateId = Candidate, snapshot, intent });
            selected.Is(new { artwork = "ready" });
            var changed = await http.Get(rom);
            Assert.Equal(intent == "cover" ? "Beacon" : Title, changed.Text("gameName"));
            Assert.Equal("Personal correction", changed.Text("gameDeveloper"));
            Assert.Contains($"/{Platform}/Named_Boxarts/{Title}.png", artwork);
            await http.Bytes(FileUrl(changed.Text("gameBoxartFileIds")), [.. Png, 2], "image/png");
        }
        Assert.Equal(1996, (await http.Get(rom)).GetProperty("gameReleaseYear").GetInt32());
        var upload = Upload("Another.nes", Cartridge());
        upload.Add(new StringContent(Md5), "md5");
        var uploaded = await http.Api("POST", "roms", upload);
        lookups.Last().Is(new { platform = "nes", files = new[] { new { name = "Another.nes", md5 = Md5 } } });
        Assert.Equal("Beacon", uploaded.Text("gameName"));
        uploaded.GetProperty("rawGameMetadata").Is(metadata);
        Assert.Equal(before, site.SourceSnapshot());
    }

    [Fact]
    public async Task ZipRootPrefixDoesNotPermitDuplicateOrUnsafeMembers()
    {
        await using var site = new TestSite(mounted: true);
        site.Settings["SHARED_ROM_METADATA_ENABLED"] = "true";
        site.Source("roms/nes/Duplicate.zip", ZippedCartridge("Nested/Pulse.nes", "./Nested/Pulse.nes"));
        site.Source("roms/nes/Parent.zip", ZippedCartridge("./../Pulse.nes"));
        site.Source("roms/nes/Interior.zip", ZippedCartridge("./Nested/./Pulse.nes"));
        site.Source("roms/nes/Absolute.zip", ZippedCartridge(".//Pulse.nes"));
        site.Source("roms/nes/Encoded.zip", ZippedCartridge("./Nested/%2e%2e/Pulse.nes"));
        await site.StartIndexedAsync();
        using var http = site.Client();
        await RunJob(http, site, "metadata", total: 5, errors: 5);
        var games = await http.Get("roms");
        foreach (var game in games.GetProperty("roms").EnumerateArray())
        {
            var identification = game.GetProperty("mountedSource").GetProperty("identification");
            Assert.Equal("ambiguous", identification.Text("mode"));
            Assert.False(identification.TryGetProperty("md5", out _));
        }
        Assert.Contains("duplicate paths", games.Rom("Duplicate.zip").GetProperty("mountedSource").Text("metadataError"));
    }

    private static byte[] ZippedCartridge(params string[] names)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in names)
            {
                using var game = archive.CreateEntry(name).Open();
                game.Write(Cartridge());
            }
            using var note = archive.CreateEntry("readme.txt").Open();
            note.Write("not a cartridge"u8);
        }
        return memory.ToArray();
    }

    private static async Task RunJob(HttpClient http, TestSite site, string operation, int total = 1, int errors = 0)
    {
        var status = await http.Api("POST", "mounted-library/" + operation, new { platform = "nes" });
        Assert.True(status.GetProperty("networkAllowed").GetBoolean());
        Assert.False(status.GetProperty("automaticMetadataEnabled").GetBoolean());
        var progress = status.GetProperty("metadata");
        Assert.Equal(operation, progress.Text("operation"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (progress.GetProperty("running").GetBoolean())
        {
            await Task.Delay(25, timeout.Token);
            progress = (await http.Get("mounted-library")).GetProperty("metadata");
        }
        Assert.Equal(total, progress.GetProperty("total").GetInt32());
        Assert.Equal(total, progress.GetProperty("processed").GetInt32());
        if (progress.GetProperty("errors").GetInt32() != errors)
            Assert.Fail($"{progress}\n{await http.Get("roms")}\n{site.Log}");
        Assert.True(progress.Timestamp("lastStartedAt") <= progress.Timestamp("lastFinishedAt"));
    }
}
