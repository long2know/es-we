using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EsWe.Service;

internal sealed record CatalogEntry(string Id, string Name, string? ShortName, string? Region, string? Revision,
    CatalogDetails Details, string[] CoverNames, string[] Aliases)
{
    internal JsonObject Candidate()
    {
        var result = new JsonObject { ["id"] = Id, ["name"] = Name };
        if (Region != null) result["region"] = Region;
        if (Revision != null) result["revision"] = Revision;
        if (ShortName != null) result["shortName"] = ShortName;
        if (Details.Year != null) result["year"] = Details.Year;
        return result;
    }
}

internal sealed class GameCatalog
{
    internal const string Revision = "90601bff67dba7057381292f17e08ed2cecbd6dc";
    private static readonly StringComparer English = StringComparer.Create(CultureInfo.GetCultureInfo("en"), false);
    private static readonly Regex Tags = new(@"(?:\s+(?:\([^()]*\)|\[[^\[\]]*\]))+$", RegexOptions.NonBacktracking);
    private readonly Dictionary<string, CatalogEntry> entries = new(StringComparer.Ordinal);
    internal AmigaCatalog? Amiga { get; }

    internal GameCatalog(string platform, ReadOnlySpan<byte> bytes)
    {
        if (platform is "amiga" or "amigacd32" or "cdtv")
            Amiga = new AmigaCatalog(platform != "amiga");
        LibretroDatabase.Read(bytes, record =>
        {
            var entry = CreateEntry(platform, record);
            // Disk hashes and TOSEC aliases must be indexed before merging identical picker releases.
            if (Amiga != null)
                entry = Amiga.Add(record, entry);
            if (entries.TryGetValue(entry.Id, out var existing))
            {
                var preferred = existing.Details.Year == null && entry.Details.Year != null ? entry : existing;
                entry = preferred with { Aliases = existing.Aliases.Union(entry.Aliases).ToArray() };
            }
            entries[entry.Id] = entry;
        });
        if (entries.Count == 0)
            throw new InvalidDataException("Libretro catalog contains no recognized game records");
    }

    internal static string Normalize(string text, bool expandAmpersand = false)
    {
        var key = new StringBuilder(text.Length);
        var space = false;
        foreach (var rune in text.Normalize(NormalizationForm.FormKD).ToLowerInvariant().EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or
                UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
                continue;
            if (expandAmpersand && rune.Value == '&')
            {
                if (key.Length > 0) key.Append(' ');
                key.Append("and");
                space = true;
            }
            else if (Rune.IsLetter(rune) || Rune.IsNumber(rune))
            {
                if (space) key.Append(' ');
                key.Append(rune);
                space = false;
            }
            else
                space = key.Length > 0;
        }
        return key.ToString();
    }

    private static CatalogEntry CreateEntry(string platform, CatalogRecord record)
    {
        var name = record.Name;
        var shortName = platform == "arcade" && !string.IsNullOrEmpty(record.RomName)
            ? Path.GetFileNameWithoutExtension(record.RomName) : null;
        var normalized = Normalize(name);
        string? Detail(string? value) =>
            string.IsNullOrEmpty(value) || normalized.Contains(Normalize(value), StringComparison.Ordinal) ? null : value;
        var region = Detail(record.Region);
        var revision = Detail(record.Revision);
        var parts = new[] { Revision, platform, name, shortName, region, revision };
        var id = MountedFs.Hash("[" + string.Join(',', parts.Select(MountedFs.JsonString)) + "]");
        var aliases = new[] { name, Tags.Replace(name, ""), record.Description, record.RomName, shortName,
                $"{name} {region} {revision}" }
            .Where(alias => !string.IsNullOrEmpty(alias)).Select(alias => Normalize(alias!)).Distinct().ToArray();
        return new CatalogEntry(id, name, shortName, region, revision, record.Details,
            !string.IsNullOrEmpty(shortName) && shortName != name ? [name, shortName] : [name], aliases);
    }

    internal CatalogEntry Select(string id)
    {
        if (!entries.TryGetValue(id, out var entry))
            throw new ApiError(409, "That game is not in this platform catalog", "invalid-candidate");
        var names = Amiga?.CoverNames(entry.Name, id);
        return names == null ? entry : entry with { CoverNames = names };
    }

    internal JsonArray Search(string normalizedQuery)
    {
        var tokens = normalizedQuery.Split(' ');
        int Score(string alias)
        {
            if (alias == normalizedQuery) return 4;
            if (alias.StartsWith(normalizedQuery, StringComparison.Ordinal)) return 3;
            if (alias.Contains(normalizedQuery, StringComparison.Ordinal)) return 2;
            return tokens.All(token => alias.Contains(token, StringComparison.Ordinal)) ? 1 : 0;
        }
        var matches = entries.Values
            .Select(entry => (Entry: entry, Score: entry.Aliases.Max(Score)))
            .Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score)
            .ThenBy(match => match.Entry.Name, English)
            .ThenBy(match => match.Entry.Id, StringComparer.Ordinal)
            .Take(12);
        var results = new JsonArray();
        foreach (var match in matches)
            results.Add(match.Entry.Candidate());
        return results;
    }
}
