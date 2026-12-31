using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal static class MountedPbp
{
    private const int HeaderBytes = 40, TocOffset = 0x800, TrackBytes = 10, MaxTracks = 99;
    private const int IndexOffset = 0x4000, EntryBytes = 32, DataOffset = 0x100000;
    private const int SectorsPerBlock = 16, BlockBytes = SectorsPerBlock * 2352, LeadIn = 150;
    private const string Malformed = "The PlayStation PBP is malformed or truncated.";

    private readonly record struct Toc(int LeadOut, int TrackSectors, int LastTrackShift)
    {
        internal bool CoveredBy(int sectors)
        {
            var discSectors = LeadOut - LeadIn;
            // pop-fe includes the lead-in in A2. Only accept that convention
            // when the entire difference is explained by final-block padding.
            return (TrackSectors <= LeadOut && LeadOut + LastTrackShift <= sectors) ||
                   (sectors - discSectors < SectorsPerBlock &&
                    TrackSectors <= discSectors && discSectors + LastTrackShift <= sectors);
        }
    }

    private readonly record struct Block(long Offset, int Length);

    private static byte[] ReadAt(FileStream stream, long position, int count)
    {
        stream.Position = position;
        var bytes = new byte[count];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static int Bcd(byte value) =>
        value / 16 < 10 && value % 16 < 10 ? value / 16 * 10 + value % 16 : -1;

    private static int Frames(ReadOnlySpan<byte> bytes)
    {
        var minutes = Bcd(bytes[0]);
        var seconds = Bcd(bytes[1]);
        var frames = Bcd(bytes[2]);
        return minutes >= 0 && seconds is >= 0 and < 60 && frames is >= 0 and < 75
            ? (minutes * 60 + seconds) * 75 + frames : -1;
    }

    private static Toc? ReadToc(ReadOnlySpan<byte> toc)
    {
        var tracks = Bcd(toc[TrackBytes + 7]);
        var leadOut = Frames(toc[(2 * TrackBytes + 7)..]);
        if (tracks is < 1 or > MaxTracks || toc[2] != 0xa0 || toc[TrackBytes + 2] != 0xa1 ||
            toc[2 * TrackBytes + 2] != 0xa2 || (toc[3 * TrackBytes] & 0x40) == 0 || leadOut < 1)
            return null;
        int previousOffset = -1, previousStart = -1, trackSectors = 0;
        for (var i = 1; i <= tracks; i++)
        {
            var entry = toc[((i + 2) * TrackBytes)..];
            var offset = Frames(entry[3..]);
            var start = Frames(entry[7..]) - LeadIn;
            if (Bcd(entry[2]) != i || offset <= previousOffset || offset >= leadOut ||
                start <= previousStart || start >= leadOut) return null;
            if (i > 1) trackSectors = Math.Max(trackSectors, previousOffset + start - previousStart);
            previousOffset = offset;
            previousStart = start;
        }
        return new Toc(leadOut, Math.Max(trackSectors, previousOffset + 1), Math.Max(0, previousStart - previousOffset));
    }

    private static bool ReadableBlock(FileStream stream, long dataStart, Block block)
    {
        var compressed = ReadAt(stream, dataStart + block.Offset, block.Length);
        try
        {
            using var data = new MemoryStream(compressed, writable: false);
            using var deflate = new DeflateStream(data, CompressionMode.Decompress);
            Span<byte> buffer = stackalloc byte[4096];
            var total = 0;
            while (total <= BlockBytes)
            {
                var read = deflate.Read(buffer);
                if (read == 0) return total == BlockBytes;
                total += read;
            }
            return false;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private static string? CheckIndex(FileStream stream, long size, long psar, Toc toc, JsonObject source)
    {
        var dataStart = psar + DataOffset;
        ReadOnlySpan<byte> index = ReadAt(stream, psar + IndexOffset, DataOffset - IndexOffset);
        Block first = default, last = default;
        for (var entry = 0; entry < index.Length; entry += EntryBytes)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(index[entry..]);
            var length = BinaryPrimitives.ReadUInt32LittleEndian(index[(entry + 4)..]);
            var end = last.Offset + last.Length;
            if (length == 0)
            {
                var count = entry / EntryBytes;
                if (count == 0 || !toc.CoveredBy(count * SectorsPerBlock))
                    return "The PlayStation PBP block index is too short for its disc table of contents.";
                var needsEnd = offset == 0 && !index[entry..].ContainsAnyExcept((byte)0);
                if (offset != end && !needsEnd)
                    return "The PlayStation PBP has an invalid final block index entry.";
                if (!ReadableBlock(stream, dataStart, first) || (count > 1 && !ReadableBlock(stream, dataStart, last)))
                    return "The PlayStation PBP has unreadable disc blocks. Encrypted packages are not supported.";
                if (needsEnd)
                    source["pbpEndPatch"] = new JsonObject { ["end"] = end, ["offset"] = psar + IndexOffset + entry };
                return null;
            }
            var blockLength = length == BlockBytes + 0x10000 ? BlockBytes : length;
            if (blockLength > BlockBytes + 100 || dataStart + offset + blockLength > size ||
                (entry > 0 && offset != end))
                return "The PlayStation PBP has an invalid block range in its index.";
            if (blockLength == BlockBytes)
                return "Uncompressed blocks in PlayStation PBP are not supported by the browser core.";
            last = new Block(offset, (int)blockLength);
            if (entry == 0) first = last;
        }
        return "The PlayStation PBP is missing its final block index entry.";
    }

    internal static string? Inspect(FileStream stream, long size, JsonObject source)
    {
        if (size > int.MaxValue) return "The PlayStation PBP exceeds the browser core’s file size limit.";
        if (size < HeaderBytes) return Malformed;
        ReadOnlySpan<byte> header = ReadAt(stream, 0, HeaderBytes);
        if (!header.StartsWith("\0PBP"u8)) return "This file does not have a PBP header.";
        long psar = HeaderBytes;
        for (var field = 8; field < HeaderBytes; field += 4)
        {
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[field..]);
            if (offset < psar || offset > size) return Malformed;
            psar = offset;
        }
        if (size - psar < 10) return Malformed;
        var prefixLength = TocOffset + (MaxTracks + 3) * TrackBytes;
        ReadOnlySpan<byte> prefix = ReadAt(stream, psar, (int)Math.Min(size - psar, prefixLength));
        if (prefix.StartsWith("PSTITLEIMG"u8))
            return "Multi-disc PlayStation PBP packages are not supported. M3U playlists can list only CHDs.";
        if (prefix.StartsWith("NPUMDIMG"u8)) return "This is a PSP PBP, not a PlayStation disc image.";
        foreach (var location in new[] { 0, 0x50, 0x400 })
        {
            if (location < prefix.Length && prefix[location..].StartsWith("\0PGD"u8))
                return "Protected PlayStation PBP packages are not supported.";
        }
        if (!prefix.StartsWith("PSISOIMG00"u8))
            return "The PBP does not contain a supported single-disc PlayStation image. PSP packages are not supported.";
        if (psar + DataOffset >= size) return Malformed;
        return ReadToc(prefix[TocOffset..]) is { } toc
            ? CheckIndex(stream, size, psar, toc, source)
            : "The PlayStation PBP has an invalid disc table of contents.";
    }
}
