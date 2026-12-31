using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EsWe.Service;

internal sealed record AmigaMatch(string? Id, string Name, string Title, string[] CoverNames,
    CatalogDetails Details, string Confidence);

internal sealed class AmigaCatalog(bool optical)
{
    private sealed record Edition(CatalogEntry Entry, string Title, string TitleKey, string[] Tosec);
    private sealed record Selection(List<Edition> Editions, bool TitleOnly = false);

    private const RegexOptions IgnoreCase = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Tags = new(@"(?:\s*(?:\([^()]*\)|\[[^\[\]]*\]))+$", RegexOptions.NonBacktracking);
    private static readonly Regex Version = new(@"[ _]v[0-9][0-9a-z.-]*(?:_[0-9a-z&-]+)*$", IgnoreCase);
    private static readonly Regex Year = new(@"\(((?:19|20)[0-9]{2})(?:-[0-9]{2}(?:-[0-9]{2})?)?\)");
    private static readonly Regex Tosec = new(Year + @"\s*\(([^()]+)\)");
    private static readonly Regex Region = new(@"\((?:Europe|USA|World|Germany)\)");
    private static readonly Regex Special = new(@"\((?:Demo|Beta|Proto|Alt|Disk|Disc)\b", IgnoreCase);
    private static readonly Regex Track = new(@"\(Track [0-9]+ of [0-9]+\)", IgnoreCase);
    private static readonly Regex Sidecar = new(@"\.(?:jpe?g|pdf|png|xml)$", IgnoreCase);
    private readonly Dictionary<string, List<Edition>> hashes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Edition>> names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Edition>> titles = new(StringComparer.Ordinal);

    internal static string CoverTitle(string name) => Tags.Replace(name, "");
    private static string BaseTitle(string name) => Version.Replace(CoverTitle(name), "").Trim();
    private static string Key(string text) => GameCatalog.Normalize(text, expandAmpersand: true);

    private static void Index(Dictionary<string, List<Edition>> map, IEnumerable<string> keys, Edition edition)
    {
        foreach (var key in keys.Distinct())
        {
            if (key.Length == 0) continue;
            if (!map.TryGetValue(key, out var group))
                map[key] = group = [];
            group.Add(edition);
        }
    }

    internal CatalogEntry Add(CatalogRecord record, CatalogEntry entry)
    {
        if (record.RomName != null && Sidecar.IsMatch(record.RomName))
            return entry;
        var aliases = new[] { record.Name, record.Description, Path.GetFileNameWithoutExtension(record.RomName) }
            .OfType<string>().Where(value => value.Length is > 0 and <= 300).ToArray();
        var tosec = aliases.Where(alias => Tosec.IsMatch(alias)).ToArray();
        if (tosec.Length > 0)
        {
            var match = Tosec.Match(tosec[0]);
            var publisher = match.Groups[2].Value.Trim();
            var details = entry.Details with
            {
                Year = entry.Details.Year ?? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture),
                Publisher = string.IsNullOrEmpty(entry.Details.Publisher) && Key(publisher) != ""
                    ? publisher : entry.Details.Publisher
            };
            entry = entry with { Details = details };
        }
        var title = BaseTitle(optical && tosec.Length > 0 ? tosec[0] : record.Name);
        var titleKey = Key(title);
        if (titleKey.Length == 0)
            return entry;
        var edition = new Edition(entry, title, titleKey, optical ? tosec : []);
        Index(names, aliases.Select(Key), edition);
        // Keep featured games as exact magazine aliases, never as standalone releases.
        Index(titles, aliases.Select(alias => Key(BaseTitle(alias))).Where(key =>
            !optical || tosec.Length == 0 || key == titleKey || titleKey.StartsWith(key + " ", StringComparison.Ordinal)), edition);
        if (!optical && record.Md5 is { Length: 32 } md5 && md5.All(char.IsAsciiHexDigit) &&
            (string.IsNullOrEmpty(record.RomName) || record.RomName.EndsWith(".adf", StringComparison.OrdinalIgnoreCase)))
            Index(hashes, [md5], edition);
        return entry;
    }

    private Selection? Lookup(string stem)
    {
        var editions = names.GetValueOrDefault(Key(stem)) ?? titles.GetValueOrDefault(Key(BaseTitle(stem)));
        if (editions == null)
            return null;
        var year = Year.Match(stem);
        if (!year.Success)
            return new Selection(editions);
        var supplied = int.Parse(year.Groups[1].Value, CultureInfo.InvariantCulture);
        var dated = editions.Where(edition => edition.Entry.Details.Year == supplied).ToList();
        return dated.Count > 0 ? new Selection(dated) : new Selection(editions, TitleOnly: true);
    }

    private static T? Consensus<T>(IEnumerable<T> values)
    {
        var known = values.Where(value => value != null).Distinct().Take(2).ToArray();
        return known.Length == 1 ? known[0] : default;
    }

    private AmigaMatch? Summarize(Selection? selection, bool manual = false, string confidence = "filename")
    {
        if (selection == null || selection.Editions.Count == 0)
            return null;
        var first = selection.Editions[0];
        if (selection.Editions.Any(edition => edition.TitleKey != first.TitleKey))
            return null;
        var sameTitle = titles.GetValueOrDefault(first.TitleKey)?.Where(item => item.TitleKey == first.TitleKey)
            .ToList() ?? selection.Editions;
        // A conflicting year identifies the title but cannot establish any edition details.
        List<Edition> matches = selection.TitleOnly ? [] : selection.Editions;
        List<Edition> family = selection.TitleOnly ? [] : sameTitle;
        var id = Consensus(matches.Select(item => item.Entry.Id));
        var name = id != null ? first.Entry.Name : first.Title;
        var year = Consensus(matches.Select(item => item.Entry.Details.Year))
            ?? Consensus(family.Select(item => item.Entry.Details.Year));
        var publisher = Consensus(matches.Select(item => item.Entry.Details.Publisher))
            ?? Consensus(family.Select(item => item.Entry.Details.Publisher));
        var regional = sameTitle.Select(item => item.Entry.Name)
            .Where(alias => Region.IsMatch(alias) && !Year.IsMatch(alias) && !Special.IsMatch(alias))
            .OrderBy(alias => alias.Length);
        List<string> covers = [];
        if (optical)
        {
            List<string> stems = id == null ? [] : matches.SelectMany(item => item.Tosec).ToList();
            if (stems.Count == 0)
            {
                if (id != null) covers.Add(name);
                if (year != null)
                    stems.AddRange(family.Where(item => item.Entry.Details.Year == year &&
                        item.Entry.Details.Publisher == publisher).SelectMany(item => item.Tosec));
            }
            covers.AddRange(stems.Where(alias => alias.Contains("[!]", StringComparison.Ordinal)));
            covers.AddRange(stems);
            covers.AddRange(stems.Select(alias => Track.Replace(alias, "", 1)));
            covers.AddRange(regional);
            covers.Add(name);
            covers.Add(first.Title);
        }
        else
        {
            if (manual) covers.Add(name);
            covers.Add(first.Title);
            covers.AddRange(regional);
            covers.Add(name);
        }
        var details = new CatalogDetails(
            Consensus(matches.Select(item => item.Entry.Details.Developer)),
            Consensus(matches.Select(item => item.Entry.Details.Genres)),
            Consensus(matches.Select(item => item.Entry.Details.Players)), publisher, year);
        return new AmigaMatch(id, name, first.Title, covers.Distinct().Take(3).ToArray(), details, confidence);
    }

    internal AmigaMatch? Match(JsonObject identification, JsonObject? playlist)
    {
        var name = identification["name"]!.GetValue<string>();
        if (identification["mode"]?.GetValue<string>() == "file" && name.EndsWith(".adf", StringComparison.OrdinalIgnoreCase)
            && identification["md5"]?.GetValue<string>() is { } md5 && hashes.TryGetValue(md5, out var content))
            return Summarize(new Selection(content), confidence: "content");

        var selection = Lookup(Path.GetFileNameWithoutExtension(name));
        if (selection == null && playlist?["discs"] is JsonArray discs)
        {
            List<Edition> matches = [];
            var titleOnly = false;
            foreach (var disc in discs)
            {
                if (disc?["path"]?.GetValue<string>() is not { } path ||
                    Lookup(Path.GetFileNameWithoutExtension(path)) is not { } disk)
                    return null;
                matches.AddRange(disk.Editions);
                titleOnly |= disk.TitleOnly;
            }
            selection = new Selection(matches, titleOnly);
        }
        return Summarize(selection);
    }

    internal string[]? CoverNames(string name, string? id)
    {
        var selection = id == null ? Lookup(name) :
            new Selection(names.GetValueOrDefault(Key(name))?.Where(item => item.Entry.Id == id).ToList() ?? []);
        return Summarize(selection, manual: true)?.CoverNames;
    }
}
