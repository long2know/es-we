using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private const int IdentificationLimit = 100 * 1024 * 1024;
    private static readonly HashSet<string> NonPayloadExtensions =
        [".chd", ".cue", ".m3u", ".m3u8", ".iso", ".ccd", ".gdi", ".pbp", ".7z", ".rar"];

    private async Task<JsonObject> IdentifyContentAsync(RomRow rom, JsonObject source, CancellationToken ct)
    {
        var revision = source["revision"]!.GetValue<string>();
        var extension = Path.GetExtension(rom.FileName).ToLowerInvariant();
        var zip = extension == ".zip" && rom.Platform != "arcade" && !AmigaSystem(rom.Platform);
        var version = zip ? 2 : 1;
        if (source["identification"] is JsonObject previous && previous["revision"]?.GetValue<string>() == revision)
        {
            // Version 1 rejected ZIP members rooted at "./". Reuse all other revision-matched results.
            var cachedVersion = previous["version"]?.GetValue<int>();
            if (cachedVersion == version || cachedVersion == 1 &&
                (previous["mode"]?.GetValue<string>() != "ambiguous" ||
                 previous["error"]?.GetValue<string>() != "Invalid mounted source path"))
                return previous;
        }

        var identification = new JsonObject
        {
            ["mode"] = "name-only",
            ["name"] = Path.GetFileName(rom.FileName),
            ["revision"] = revision,
            ["version"] = version
        };
        JsonObject FilenameOnly(string error)
        {
            identification["error"] = error;
            return identification;
        }

        if (AmigaSystem(rom.Platform) && extension is ".zip" or ".lha" or ".adz" or ".dms" or ".hdf" or ".hdz")
            return FilenameOnly("Amiga archives and hardfiles are identified by filename only");
        if (source["unsupportedReason"] != null || NonPayloadExtensions.Contains(extension))
            return FilenameOnly("Container or unsupported-format bytes are not catalog cartridge/track hashes; filename fallback only");

        var file = CheckMetadataSource(rom, source);
        await using var stream = file.OpenRead();
        if (stream.Length is 0 or > IdentificationLimit)
            return FilenameOnly("Content is empty or larger than the 100 MiB identification limit; filename fallback only");
        if (zip)
        {
            try
            {
                await IdentifyZipAsync(stream, rom.Platform, identification, ct);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException ||
                error is OperationCanceledException && !ct.IsCancellationRequested)
            {
                identification["mode"] = "ambiguous";
                identification["error"] = error is OperationCanceledException ? "ZIP inspection timed out" : error.Message;
            }
        }
        else
        {
            var result = await HashContentAsync(stream, null, ct);
            identification["mode"] = rom.Platform == "arcade" ? "arcade-set" : "file";
            identification["bytes"] = result.Bytes;
            identification["md5"] = result.Md5;
            identification["hashedAt"] = Api.Now();
        }
        if (MountedFs.Stat(stream).Revision != revision)
            throw MetadataStale();
        return identification;
    }

    private static async Task IdentifyZipAsync(Stream stream, string platform, JsonObject identification, CancellationToken ct)
    {
        CheckDirectoryBounds(stream);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > 256)
            throw new InvalidDataException("ZIP contains more than 256 entries");
        var extensions = PlatformRegistry.All[platform].FileExtensions
            .Where(ext => ext != ".zip" && !NonPayloadExtensions.Contains(ext)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (platform is "atari2600" or "atari5200" or "atari7800" or "genesis" or "megadrive")
            extensions.Add(".bin");
        var names = new HashSet<string>(StringComparer.Ordinal);
        long expanded = 0;
        ZipArchiveEntry? candidate = null;
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName == "./") continue;
            var path = entry.FullName.StartsWith("./", StringComparison.Ordinal) ? entry.FullName[2..] : entry.FullName;
            var directory = path.EndsWith('/');
            if (directory) path = path[..^1];
            MountedFs.ValidateRelativePath(path);
            if (!names.Add(path) || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new InvalidDataException("ZIP contains duplicate paths or symbolic links");
            if (directory) continue;
            if (entry.Length < 0 || entry.Length > IdentificationLimit - expanded ||
                (double)entry.Length / Math.Max(1, entry.CompressedLength) > 1000)
                throw new InvalidDataException("ZIP expanded size or compression ratio exceeds identification limits");
            expanded += entry.Length;
            if (path.Split('/').Any(part => part.StartsWith('.') || part == "__MACOSX"))
                continue;
            if (entry.IsEncrypted)
                throw new InvalidDataException("Encrypted ZIP entries cannot be identified safely");
            if (!extensions.Contains(Path.GetExtension(path))) continue;
            if (candidate != null)
                throw new InvalidDataException("Ambiguous ZIP: multiple eligible ROM payloads; no member was selected");
            candidate = entry;
        }
        if (candidate == null)
        {
            identification["error"] = "ZIP has no eligible payload for this platform; filename fallback only";
            return;
        }
        if (candidate.Length == 0)
            throw new InvalidDataException("ZIP ROM payload is empty");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await using var payload = await candidate.OpenAsync(timeout.Token);
        var result = await HashContentAsync(payload, candidate, timeout.Token);
        identification["mode"] = "zip-entry";
        identification["payloadName"] = candidate.FullName;
        identification["bytes"] = result.Bytes;
        identification["md5"] = result.Md5;
        identification["hashedAt"] = Api.Now();
    }

    // ZipArchive materializes its central directory before exposing the entries.
    private static void CheckDirectoryBounds(Stream stream)
    {
        var tail = new byte[Math.Min(stream.Length, ushort.MaxValue + 22)];
        stream.Seek(-tail.Length, SeekOrigin.End);
        stream.ReadExactly(tail);
        for (var index = tail.Length - 22; index >= 0; index--)
        {
            var end = tail.AsSpan(index);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end) != 0x06054b50 ||
                BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) + 22 != end.Length) continue;
            ulong count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            ulong size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            if (count == ushort.MaxValue || size == uint.MaxValue)
            {
                Span<byte> locator = stackalloc byte[20];
                Span<byte> zip64 = stackalloc byte[56];
                stream.Seek(-end.Length - locator.Length, SeekOrigin.End);
                stream.ReadExactly(locator);
                var offset = BinaryPrimitives.ReadInt64LittleEndian(locator[8..]);
                if (BinaryPrimitives.ReadUInt32LittleEndian(locator) != 0x07064b50 || offset < 0 || offset >= stream.Length)
                    break;
                stream.Position = offset;
                stream.ReadExactly(zip64);
                if (BinaryPrimitives.ReadUInt32LittleEndian(zip64) != 0x06064b50)
                    break;
                count = BinaryPrimitives.ReadUInt64LittleEndian(zip64[32..]);
                size = BinaryPrimitives.ReadUInt64LittleEndian(zip64[40..]);
            }
            if (count > 256)
                throw new InvalidDataException("ZIP contains more than 256 entries");
            if (size > 4 * 1024 * 1024)
                throw new InvalidDataException("ZIP directory or read range exceeds inspection limits");
            stream.Position = 0;
            return;
        }
        throw new InvalidDataException("Invalid ZIP directory");
    }

    private static readonly uint[] PayloadCrcTable = Enumerable.Range(0, 256).Select(index =>
    {
        var crc = (uint)index;
        for (var i = 0; i < 8; i++)
            crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
        return crc;
    }).ToArray();

    private static async Task<(long Bytes, string Md5)> HashContentAsync(Stream stream, ZipArchiveEntry? entry,
        CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        var buffer = new byte[64 * 1024];
        long total = 0;
        var crc = uint.MaxValue;
        while (await stream.ReadAsync(buffer, ct) is var read && read > 0)
        {
            total += read;
            if (total > IdentificationLimit)
                throw new InvalidDataException("Mounted content changed or exceeds the 100 MiB identification limit");
            if (entry != null)
            {
                if (total > entry.Length)
                    throw new InvalidDataException("ZIP payload size disagrees with its directory entry");
                for (var i = 0; i < read; i++)
                    crc = PayloadCrcTable[(crc ^ buffer[i]) & 255] ^ (crc >> 8);
            }
            hash.AppendData(buffer, 0, read);
        }
        if (entry != null && (total != entry.Length || ~crc != entry.Crc32))
            throw new InvalidDataException("ZIP payload size or CRC disagrees with its directory entry");
        return (total, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }
}
