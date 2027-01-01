using System.IO.Compression;
using System.Text.Json.Nodes;
using Dapper;

namespace EsWe.Service;

internal sealed record ScrapeSystem(string System, string Platform);
internal sealed record ScrapePayload(string Name, long Size, string Crc);
internal sealed record ScrapeTarget(RomRow Rom, JsonObject Source, string Snapshot, string System,
    HashSet<string> Existing, bool MissingMetadata, bool ProtectedCover)
{
    internal bool Needs(string asset, IReadOnlySet<string> overwrite) =>
        !(asset == "covers" && ProtectedCover) &&
        (overwrite.Contains(asset) || (asset == "metadata" ? MissingMetadata : !Existing.Contains(asset)));

    internal int PlatformId(string provider)
    {
        // Some ES-DE folders share an emulator platform but have distinct provider catalogs.
        var system = System.ToLowerInvariant();
        var platform = system is "neogeo" or "pcenginecd" or "supergrafx" or "megadrive" or "md"
            ? system : Rom.Platform;
        (int screenScraper, int gamesDb) = platform switch
        {
            "3do" => (29, 25),
            "amiga" or "amiga600" or "amiga1200" => (64, 4911),
            "amigacd32" => (130, 4947),
            "arcade" => (75, 23),
            "arduboy" => (263, 0),
            "atari2600" => (26, 22),
            "atari5200" => (40, 26),
            "atari7800" => (41, 27),
            "atarijaguar" => (27, 28),
            "atarilynx" => (28, 4924),
            "c64" => (66, 40),
            "cdtv" => (129, 0),
            "channelf" => (80, 4928),
            "colecovision" => (48, 31),
            "fds" => (106, 4936),
            "gameandwatch" => (52, 4950),
            "gamegear" => (21, 20),
            "gb" => (9, 4),
            "gba" => (12, 5),
            "gbc" => (10, 41),
            "genesis" => (1, 18),
            "megadrive" or "md" => (1, 36),
            "n64" => (14, 3),
            "nds" => (15, 8),
            "neogeo" => (142, 24),
            "neogeocd" => (70, 4956),
            "nes" => (3, 7),
            "ngp" => (25, 4922),
            "ngpc" => (82, 4923),
            "odyssey2" or "videopac" => (104, 4927),
            "pcengine" => (31, 34),
            "pcenginecd" => (114, 4955),
            "psx" => (57, 10),
            "saturn" => (22, 17),
            "sega32x" => (19, 33),
            "segacd" => (20, 21),
            "sg-1000" => (109, 4949),
            "sms" => (2, 35),
            "snes" => (4, 6),
            "supergrafx" => (105, 0),
            "uzebox" => (216, 0),
            "vb" => (11, 4918),
            "vectrex" => (102, 4939),
            "vic20" => (73, 4945),
            "wonderswan" => (45, 4925),
            "wonderswancolor" => (46, 4926),
            _ => (0, 0)
        };
        var id = provider == "screenscraper" ? screenScraper : gamesDb;
        return id != 0 ? id : throw new ApiError(422, "This provider has no catalog for the mounted system", "scraper-unsupported");
    }
}

internal sealed partial class MountedLibrary
{
    private const string ScrapeEligible = ActiveMounted + " AND json_extract(r.mounted_source, '$.groupedBy') IS NULL";
    private static readonly string[] ScrapeFields =
        ["gameName", "gameDescription", "gameDeveloper", "gamePublisher", "gameGenres", "gamePlayers", "gameReleaseDate"];
    private const string ScrapeFolder = """
        substr(json_extract(r.mounted_source, '$.path'), 1, instr(json_extract(r.mounted_source, '$.path'), '/') - 1)
        """;

    internal ScrapeSystem[] ScrapeSystems()
    {
        using var db = Db.Open();
        return db.Query<ScrapeSystem>($"""
            SELECT DISTINCT {ScrapeFolder} AS system, r.platform FROM roms r WHERE {ScrapeEligible} ORDER BY 1
            """).Where(item => item.System is { Length: > 0 } && ResolveIndexedPlatform(item.System, item.Platform) != null).ToArray();
    }

    internal string[] ScrapeIds(string? system)
    {
        using var db = Db.Open();
        return db.Query<string>($"""
            SELECT r.id FROM roms r WHERE {ScrapeEligible} AND (@System IS NULL OR {ScrapeFolder} = @System)
            ORDER BY r.id
            """, new { System = system }).ToArray();
    }

    internal ScrapeTarget ScrapeRom(string id, string? expected = null)
    {
        CheckMetadataPolicy();
        using var db = Db.Open();
        var rom = db.QuerySingleOrDefault<RomRow>("""
            SELECT * FROM roms WHERE id = @Id AND status = 1 AND user_id IS NULL AND mounted_source IS NOT NULL
                AND json_extract(mounted_source, '$.groupedBy') IS NULL
            """, new { Id = id }) ?? throw new ApiError(404, "Mounted ROM not found");
        var source = MetadataSource(rom);
        var path = MediaPath(source);
        var system = path.Split('/', 2)[0];
        if (MediaFileId(source) != rom.FileId || ResolveIndexedPlatform(system, rom.Platform) == null || !EsdeOverlayStore.SafePath(path))
            throw MetadataUnavailable();
        var snapshot = MatchSnapshot(rom);
        if (expected != null && snapshot != expected) throw MetadataStale();
        AssertSourceRevision(db, source);
        if (source["playlist"]?["discs"] is JsonArray discs && source["playlist"]?["inferred"] == null)
            foreach (var disc in discs) AssertMember(db, rom.Platform, disc!.AsObject());

        var existing = new HashSet<string>(StringComparer.Ordinal);
        var local = source["esde"]?["metadata"];
        var manual = ManualFields(source);
        var present = ScrapeFields.Count(key => HasDatabaseValue(rom, key) || local?[key] != null || manual.Contains(key));
        if (present != 0) existing.Add("metadata");
        var protectCover = ManualArtwork(rom, source) || source["artworkMatch"] != null;
        if (protectCover || !string.IsNullOrWhiteSpace(rom.GameBoxartFileIds)) existing.Add("covers");
        if (source["esde"]?["media"] is JsonArray media)
            foreach (var item in media)
                if (item?["kind"]?.GetValue<string>() is { } kind && EsdeAsset.MaxBytes(kind) > 0) existing.Add(kind);
        return new(rom, source, snapshot, system, existing, present < ScrapeFields.Length, protectCover);
    }

    internal async Task<ScrapePayload?> ScrapePayloadAsync(ScrapeTarget target, bool needCrc, CancellationToken ct)
    {
        var (rom, source) = (target.Rom, target.Source);
        var name = Path.GetFileName(MediaPath(source));
        var extension = Path.GetExtension(name).ToLowerInvariant();
        var zip = extension == ".zip" && rom.Platform != "arcade";
        if ((!needCrc && !zip) || source["unsupportedReason"] != null || source["playlist"] != null ||
            NonPayloadExtensions.Contains(extension) ||
            AmigaSystem(rom.Platform) && extension is ".zip" or ".lha" or ".adz" or ".dms" or ".hdf" or ".hdz")
            return null;

        await using var stream = CheckMetadataSource(rom, source).OpenRead();
        var size = stream.Length;
        if (size is 0 or > IdentificationLimit) return null;
        uint crc;
        if (zip)
        {
            try
            {
                var identified = new JsonObject();
                await IdentifyZipAsync(stream, rom.Platform, identified, ct);
                if (identified["payloadName"]?.GetValue<string>() is not { } payload) return null;
                if (MountedFs.Stat(stream).Revision != MediaRevision(source)) throw MetadataStale();
                // IdentifyZipAsync already checked the expanded bytes against this directory CRC.
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                var entry = archive.GetEntry(payload) ?? throw new InvalidDataException();
                name = entry.Name;
                if (name.Length > 255 || name.Any(char.IsControl)) throw new InvalidDataException();
                size = entry.Length;
                crc = entry.Crc32;
            }
            catch (Exception error) when (!ct.IsCancellationRequested &&
                error is InvalidDataException or IOException or NotSupportedException or OperationCanceledException)
            {
                throw new ApiError(422, "ZIP identification requires an explicit title search", "scraper-ambiguous");
            }
        }
        else
        {
            crc = uint.MaxValue;
            var buffer = new byte[64 * 1024];
            for (long remaining = size; remaining > 0; remaining -= buffer.Length)
            {
                var count = (int)Math.Min(buffer.Length, remaining);
                try
                {
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, count), ct);
                }
                catch (EndOfStreamException) { throw MetadataStale(); }
                catch (IOException) { throw MetadataUnavailable(); }
                for (var i = 0; i < count; i++)
                    crc = PayloadCrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            }
            crc = ~crc;
        }
        if (MountedFs.Stat(stream).Revision != MediaRevision(source)) throw MetadataStale();
        return new(name, size, crc.ToString("X8"));
    }
}
