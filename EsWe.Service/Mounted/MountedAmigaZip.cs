using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private const int FloppyByteLimit = 11 * 1024 * 1024;
    private const int ArchiveByteLimit = 128 * 1024 * 1024;

    private static bool IsFloppyZip(MountedRoot root, string relative, string revision)
    {
        using var stream = root.Open(relative);
        var stat = MountedFs.Stat(stream);
        const string changed = "Mounted ZIP changed during scan; retry the scan";
        if (stat.Revision != revision) throw new IOException(changed);
        var valid = SinglePayloadZip(stream, stat.Size);
        if (MountedFs.Stat(stream) != stat) throw new IOException(changed);
        return valid;
    }

    // The scanner checks the bounded directory only. Playback verifies the expanded payload and CRC.
    private static bool SinglePayloadZip(FileStream stream, long size, PlatformDefinition? game = null)
    {
        var archiveLimit = game == null ? ArchiveByteLimit : IdentificationLimit;
        var payloadLimit = game == null ? FloppyByteLimit : IdentificationLimit;
        try
        {
            if (size <= 0 || size > archiveLimit || !SafeCentralDirectory(stream, size, game == null ? 4096 : 256))
                return false;
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true, CodePagesEncodingProvider.Instance.GetEncoding(437));
            var entries = new HashSet<string>();
            var paths = new Dictionary<string, string>();
            var found = false;
            long expanded = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.IsEncrypted || (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000 ||
                    entry.Length < 0 || entry.Length > archiveLimit - expanded ||
                    entry.CompressedLength < 0 || entry.CompressedLength > size ||
                    entry.Length > 1000 * Math.Max(1, entry.CompressedLength)) return false;
                expanded += entry.Length;
                if (game != null && entry.FullName == "./" && entry.Length == 0) continue;
                if (game != null && (entry.FullName.Contains('\\') || entry.FullName.StartsWith("././", StringComparison.Ordinal)))
                    return false;
                var name = entry.FullName.Replace('\\', '/');
                while (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
                var directory = name.EndsWith('/') || (entry.ExternalAttributes & 0x10) != 0 ||
                    (entry.ExternalAttributes >> 16 & 0xf000) == 0x4000;
                if (name.EndsWith('/')) name = name[..^1];
                if ((directory && entry.Length != 0) || name.Length > 512 || !entries.Add(name) ||
                    !SafeArchivePath(name, directory, paths)) return false;
                if (directory || Regex.IsMatch(name, @"(?:^|/)(?:\.|__MACOSX/)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    continue;
                var ext = Extension(name).ToLowerInvariant();
                if (game == null ? IsFloppyExtension(ext) : ext != ".zip" && game.FileExtensions.Contains(ext))
                {
                    if (found || entry.Length == 0 || entry.Length > payloadLimit) return false;
                    found = true;
                }
                else if (IsAmigaArchiveMedia(ext) || ext == ".slave" ||
                    game != null && (KnownRomExtensions.Contains(ext) || OptInMediaExtensions.Contains(ext) ||
                        ext is ".gz" or ".gzip" or ".tar"))
                    return false;
            }
            return found;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static bool SafeArchivePath(string name, bool directory, Dictionary<string, string> paths)
    {
        var parts = name.Split('/');
        if (parts.Length > 32) return false;
        var prefix = "";
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part is "" or "." or ".." or "constructor" or "__proto__" or "__defineGetter__" or "__defineSetter__" or
                "hasOwnProperty" or "__lookupGetter__" or "__lookupSetter__" or "isPrototypeOf" or "propertyIsEnumerable" or
                "toString" or "valueOf" or "toLocaleString" || Regex.IsMatch(part, @"[\p{Cc}\uFFFD:""|<>]|%[\da-fA-F]{2}"))
                return false;
            var path = prefix + part;
            var key = path.Normalize(NormalizationForm.FormC).ToLowerInvariant();
            prefix = directory || i < parts.Length - 1 ? path + "/" : path;
            if (paths.TryGetValue(key, out var previous) && prefix != previous) return false;
            paths[key] = prefix;
        }
        return true;
    }

    // Bound allocation before ZipArchive materializes entries. The standard API
    // doesn't expose compression methods; accept only stored/deflated entries.
    private static bool SafeCentralDirectory(FileStream stream, long size, int maxEntries)
    {
        static ushort U16(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[offset..]);
        static uint U32(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
        static long I64(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadInt64LittleEndian(bytes[offset..]);

        var tail = new byte[Math.Min(size, 22 + ushort.MaxValue)];
        stream.Position = size - tail.Length;
        stream.ReadExactly(tail);
        var end = tail.Length - 22;
        while (end >= 0 && (U32(tail, end) != 0x06054b50 || end + 22 + U16(tail, end + 20) != tail.Length))
            end--;
        if (end < 0 || U32(tail, end + 4) != 0 || U16(tail, end + 8) != U16(tail, end + 10))
            return false;
        long count = U16(tail, end + 10), length = U32(tail, end + 12), position = U32(tail, end + 16);
        var limit = size - tail.Length + end;
        if (count == ushort.MaxValue || length == uint.MaxValue || position == uint.MaxValue)
        {
            if (limit < 76) return false;
            var locator = new byte[20];
            stream.Position = limit - 20;
            stream.ReadExactly(locator);
            var location = I64(locator, 8);
            if (U32(locator, 0) != 0x07064b50 || location < 0 || location > limit - 76) return false;
            var zip64 = new byte[56];
            stream.Position = location;
            stream.ReadExactly(zip64);
            if (U32(zip64, 0) != 0x06064b50 || I64(zip64, 16) != 0 || I64(zip64, 24) != I64(zip64, 32)) return false;
            count = I64(zip64, 32);
            length = I64(zip64, 40);
            position = I64(zip64, 48);
            limit = location;
        }
        if (count < 1 || count > maxEntries || length is < 46 or > 4 * 1024 * 1024 ||
            position < 0 || position > limit - length) return false;
        var central = new byte[length];
        stream.Position = position;
        stream.ReadExactly(central);
        var offset = 0;
        for (var entry = 0; entry < count; entry++)
        {
            if (offset > central.Length - 46 || U32(central, offset) != 0x02014b50 ||
                U16(central, offset + 10) is not (0 or 8)) return false;
            offset += 46 + U16(central, offset + 28) + U16(central, offset + 30) + U16(central, offset + 32);
        }
        return offset == central.Length;
    }
}
