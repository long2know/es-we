using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;

namespace EsWe.Service;

internal static class EsdeGamelist
{
    internal const int MaxBytes = 32 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
    private static readonly Dictionary<string, string> TextFields = new(StringComparer.Ordinal)
    {
        ["desc"] = "gameDescription",
        ["developer"] = "gameDeveloper",
        ["genre"] = "gameGenres",
        ["name"] = "gameName",
        ["publisher"] = "gamePublisher"
    };

    internal static void Read(Stream stream, Action<string, JsonObject> accept, CancellationToken ct = default)
    {
        if (stream.Length > MaxBytes)
            throw new InvalidDataException("Oversized ES-DE gamelist");

        using var text = new StreamReader(stream, Utf8, detectEncodingFromByteOrderMarks: false,
            bufferSize: 64 * 1024, leaveOpen: true);
        using var reader = XmlReader.Create(text, new XmlReaderSettings
        {
            // ES-DE sometimes emits alternativeEmulator alongside gameList.
            ConformanceLevel = ConformanceLevel.Fragment,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxBytes
        });
        var roots = new HashSet<string>(StringComparer.Ordinal);
        var inGameList = false;
        var count = 0;
        Dictionary<string, string>? game = null;
        string? field = null;
        var value = new StringBuilder();

        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (reader.Depth >= 16 || reader.AttributeCount > 64)
                        throw new InvalidDataException("Invalid ES-DE gamelist structure");
                    var name = reader.Name;
                    if (reader.Depth == 0)
                    {
                        if (name is not ("gameList" or "alternativeEmulator") || !roots.Add(name))
                            throw new InvalidDataException("Unexpected ES-DE gamelist root");
                        inGameList = name == "gameList";
                    }
                    else if (reader.Depth == 1 && inGameList && name == "game")
                    {
                        if (++count > 100_000)
                            throw new InvalidDataException("Too many games in ES-DE gamelist");
                        game = new(StringComparer.Ordinal);
                    }
                    else if (reader.Depth == 2 && game != null &&
                        (TextFields.ContainsKey(name) || name is "path" or "releasedate" or "players"))
                    {
                        if (!game.TryAdd(name, ""))
                            game = null;
                        else
                        {
                            field = name;
                            value.Clear();
                        }
                    }
                    else if (field != null)
                        game = null;

                    if (reader.IsEmptyElement)
                        goto case XmlNodeType.EndElement;
                    break;

                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    if (reader.Depth == 0 && Trim(reader.Value).Length != 0)
                        throw new InvalidDataException("Unexpected text outside the ES-DE gamelist");
                    if (game != null && field != null)
                    {
                        if (value.Length + reader.Value.Length > (field == "desc" ? 65_536 : 4096))
                            game = null;
                        else
                            value.Append(reader.Value);
                    }
                    break;

                case XmlNodeType.EndElement:
                    if (reader.Depth == 2)
                    {
                        if (game != null && field != null)
                            game[field] = value.ToString();
                        field = null;
                    }
                    else if (reader.Depth == 1 && game != null)
                    {
                        if (GamePath(game.GetValueOrDefault("path")) is { } relative)
                            accept(relative, Metadata(game));
                        game = null;
                    }
                    break;
            }
        }
        if (!roots.Contains("gameList"))
            throw new InvalidDataException("Missing ES-DE gameList");
    }

    internal static string? GamePath(string? path)
    {
        if (path == null)
            return null;
        var relative = path.StartsWith("./", StringComparison.Ordinal) ? path[2..] : path;
        if (Regex.IsMatch(relative, @"^[A-Za-z][A-Za-z0-9+.-]*:|%[a-fA-F0-9]{2}|[\\\p{Cc}\uFEFF]") ||
            relative.Split('/').Any(segment => segment is "" or "." or ".."))
            return null;
        return relative;
    }

    // JavaScript treats BOM as whitespace but not U+0085 (NEXT LINE).
    private static string Trim(string text)
    {
        static bool Space(char c) => c == '\uFEFF' || c != '\u0085' && char.IsWhiteSpace(c);
        int start = 0, end = text.Length;
        while (start < end && Space(text[start])) start++;
        while (start < end && Space(text[end - 1])) end--;
        return text[start..end];
    }

    private static JsonObject Metadata(Dictionary<string, string> game)
    {
        var metadata = new JsonObject();
        foreach (var (name, key) in TextFields)
        {
            if (game.TryGetValue(name, out var value) && Trim(value) is { Length: > 0 } text)
                metadata[key] = name == "genre" ? text.Replace(';', ',') : text;
        }

        if (game.TryGetValue("releasedate", out var rawDate))
        {
            var release = Trim(rawDate);
            var endOfDay = release.Length == 15 && release.EndsWith("T240000", StringComparison.Ordinal);
            if (DateTimeOffset.TryParseExact(endOfDay ? release[..8] : release, ["yyyyMMdd", "yyyyMMdd'T'HHmmss"],
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date) &&
                (!endOfDay || date.Date < DateTime.MaxValue.Date))
                metadata["gameReleaseDate"] = date.ToUnixTimeMilliseconds() + (endOfDay ? 86_400_000 : 0);
        }

        if (game.TryGetValue("players", out var players))
        {
            var match = Regex.Match(Trim(players), @"^([0-9]{1,3})(?:[\p{Z}\t-\r\uFEFF]*-[\p{Z}\t-\r\uFEFF]*([0-9]{1,3}))?$");
            if (match.Success)
            {
                var minimum = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                var maximum = match.Groups[2].Success
                    ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : minimum;
                if (minimum > 0 && maximum >= minimum)
                    metadata["gamePlayers"] = maximum;
            }
        }
        return metadata;
    }

    internal static JsonObject SelectedFields(JsonObject selected)
    {
        static ApiError Invalid() => new(400, "Invalid ES-DE metadata");

        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, key) in TextFields)
        {
            if (selected[key] == null) continue;
            if (selected[key] is not JsonValue value || !value.TryGetValue<string>(out var text) ||
                text.Length > (name == "desc" ? 65_536 : 4096))
                throw Invalid();
            try
            {
                fields[name] = XmlConvert.VerifyXmlChars(text);
            }
            catch (XmlException)
            {
                throw Invalid();
            }
        }
        if (selected["gamePlayers"] is { } players)
        {
            if (!int.TryParse(players.ToJsonString(), CultureInfo.InvariantCulture, out var count) || count is < 1 or > 999)
                throw Invalid();
            fields["players"] = XmlConvert.ToString(count);
        }
        if (selected["gameReleaseDate"] is { } release)
        {
            if (!long.TryParse(release.ToJsonString(), CultureInfo.InvariantCulture, out var date) ||
                date < DateTimeOffset.MinValue.ToUnixTimeMilliseconds() || date > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
                throw Invalid();
            fields["releasedate"] = DateTimeOffset.FromUnixTimeMilliseconds(date)
                .ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture);
        }
        return Metadata(fields);
    }

    internal static byte[] Write(IEnumerable<(string Path, JsonObject Metadata)> games)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) }))
        {
            writer.WriteStartElement("gameList");
            foreach (var (path, metadata) in games)
            {
                writer.WriteStartElement("game");
                writer.WriteElementString("path", "./" + path);
                foreach (var (name, key) in TextFields)
                {
                    if (metadata[key] is { } text)
                        writer.WriteElementString(name, text.GetValue<string>());
                }
                if (metadata["gameReleaseDate"] is { } release)
                {
                    var date = DateTimeOffset.FromUnixTimeMilliseconds(release.GetValue<long>());
                    writer.WriteElementString("releasedate", date.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture));
                }
                if (metadata["gamePlayers"] is { } players)
                    writer.WriteElementString("players", XmlConvert.ToString(players.GetValue<int>()));
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        return stream.ToArray();
    }
}
