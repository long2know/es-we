using System.Buffers.Binary;
using System.Text;

namespace EsWe.Service;

internal sealed record CatalogRecord(string Name, string? Description, string? RomName, string? Md5,
    string? Region, string? Revision, CatalogDetails Details);

internal sealed record CatalogDetails(string? Developer, string? Genres, int? Players, string? Publisher, int? Year);

// A Libretro database is a sequence of MessagePack maps followed by the record count.
// Read directly from the bounded response, without staging any file under a source tree.
internal ref struct LibretroDatabase(ReadOnlySpan<byte> data)
{
    private ReadOnlySpan<byte> remaining = data;

    internal static void Read(ReadOnlySpan<byte> bytes, Action<CatalogRecord> add)
    {
        if (bytes.Length < 24 || !bytes.StartsWith("RARCHDB"u8))
            throw new InvalidDataException("Invalid Libretro database header");
        var offset = checked((int)BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]));
        if (offset == 0)
        {
            // Some upstream databases leave the header offset unset.
            var index = bytes[^20..].LastIndexOf("count"u8);
            if (index >= 2)
                offset = bytes.Length - 20 + index - 2;
        }
        if (offset <= 16 || offset >= bytes.Length || bytes[offset - 1] != 0xc0)
            throw new InvalidDataException("Invalid Libretro database offset");

        var metadata = new LibretroDatabase(bytes[offset..]);
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        metadata.ReadMap(fields);
        if (fields.GetValueOrDefault("count") is not long count || count is <= 0 or > 250_000)
            throw new InvalidDataException("Invalid Libretro database count");

        var records = new LibretroDatabase(bytes[16..(offset - 1)]);
        for (var i = 0; i < count; i++)
        {
            fields.Clear();
            records.ReadMap(fields);
            if (fields.GetValueOrDefault("name") is not string name || name.Trim().Length is < 1 or > 300)
                continue;
            add(new CatalogRecord(name.Trim(), Text("description"), Text("rom_name"), Detail("md5"),
                Detail("region"), Detail("revision"), new CatalogDetails(Text("developer"), Text("genre"),
                    Integer("users", 1, 100), Text("publisher"), Integer("releaseyear", 1900, 2100))));
        }
        if (!records.remaining.IsEmpty)
            throw new InvalidDataException("Unexpected trailing Libretro records");

        string? Text(string key) => fields.GetValueOrDefault(key) as string;
        string? Detail(string key) => Text(key)?.Trim() is { } value ? value[..Math.Min(value.Length, 80)] : null;
        int? Integer(string key, int min, int max) =>
            fields.GetValueOrDefault(key) is long n && n >= min && n <= max ? (int)n : null;
    }

    private ReadOnlySpan<byte> Take(int length)
    {
        if ((uint)length > (uint)remaining.Length)
            throw new InvalidDataException("Truncated Libretro database");
        var value = remaining[..length];
        remaining = remaining[length..];
        return value;
    }

    private int Length(int width) => width switch
    {
        1 => Take(1)[0],
        2 => BinaryPrimitives.ReadUInt16BigEndian(Take(2)),
        4 => checked((int)BinaryPrimitives.ReadUInt32BigEndian(Take(4))),
        _ => throw new InvalidDataException()
    };

    private void ReadMap(Dictionary<string, object?> fields)
    {
        var count = Take(1)[0] switch
        {
            >= 0x80 and <= 0x8f and var tag => tag & 15,
            0xde => Length(2),
            0xdf => Length(4),
            _ => throw new InvalidDataException("Expected a Libretro record")
        };
        if (count > 1024)
            throw new InvalidDataException("Libretro record exceeds the field limit");
        for (var i = 0; i < count; i++)
        {
            if (Value() is not string key)
                throw new InvalidDataException("Invalid Libretro field name");
            fields[key] = Value();
        }
    }

    private object? Value(int depth = 0)
    {
        if (depth > 12)
            throw new InvalidDataException("Nested Libretro field exceeds the depth limit");
        var tag = Take(1)[0];
        return tag switch
        {
            < 0x80 => (long)tag,
            < 0x90 => Skip((tag & 15) * 2, depth),
            < 0xa0 => Skip(tag & 15, depth),
            < 0xc0 => Encoding.UTF8.GetString(Take(tag & 31)),
            0xc0 => null,
            0xc2 or 0xc3 => tag == 0xc3,
            >= 0xc4 and <= 0xc6 => Convert.ToHexStringLower(Take(Length(1 << (tag - 0xc4)))),
            0xca => BinaryPrimitives.ReadSingleBigEndian(Take(4)),
            0xcb => BinaryPrimitives.ReadDoubleBigEndian(Take(8)),
            0xcc => (long)Take(1)[0],
            0xcd => (long)BinaryPrimitives.ReadUInt16BigEndian(Take(2)),
            0xce => (long)BinaryPrimitives.ReadUInt32BigEndian(Take(4)),
            0xcf => checked((long)BinaryPrimitives.ReadUInt64BigEndian(Take(8))),
            0xd0 => (long)(sbyte)Take(1)[0],
            0xd1 => (long)BinaryPrimitives.ReadInt16BigEndian(Take(2)),
            0xd2 => (long)BinaryPrimitives.ReadInt32BigEndian(Take(4)),
            0xd3 => BinaryPrimitives.ReadInt64BigEndian(Take(8)),
            >= 0xd9 and <= 0xdb => Encoding.UTF8.GetString(Take(Length(1 << (tag - 0xd9)))),
            0xdc or 0xdd => Skip(Length(tag == 0xdc ? 2 : 4), depth),
            0xde or 0xdf => Skip(checked(Length(tag == 0xde ? 2 : 4) * 2), depth),
            >= 0xe0 => (long)(sbyte)tag,
            _ => throw new InvalidDataException("Unknown Libretro value")
        };
    }

    private object? Skip(int count, int depth)
    {
        if (count > remaining.Length)
            throw new InvalidDataException("Truncated Libretro field");
        for (var i = 0; i < count; i++)
            Value(depth + 1);
        return null;
    }
}
