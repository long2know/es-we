using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private const int MaxFloppies = 20, MaxChds = 8;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly Regex DiskLabel = new(@"\(dis[ck]\s+([0-9]{1,2})\s+of\s+([0-9]{1,2})\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool PlaylistPath(string path) => Extension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase);

    private static bool AcceptsDisc(bool amiga, string ext) =>
        amiga ? IsFloppyExtension(ext) || ext == ".zip" : ext == ".chd";

    private static string TrimLine(string line)
    {
        static bool Space(char c) => c == '\ufeff' || (c != '\u0085' && char.IsWhiteSpace(c));
        int first = 0, end = line.Length;
        while (first < end && Space(line[first])) first++;
        while (end > first && Space(line[end - 1])) end--;
        return line[first..end];
    }

    private static void PlaylistIssue(JsonObject source, string code, string message, int? line = null)
    {
        var issue = new JsonObject { ["code"] = code };
        if (line != null) issue["line"] = line.Value;
        source["playlistIssue"] = issue;
        source["unsupportedReason"] = message;
    }

    private static string? ReadPlaylist(MountedRoot root, ScanItem descriptor)
    {
        using var stream = root.Open(descriptor.Relative);
        var stat = MountedFs.Stat(stream);
        const string changed = "Mounted playlist changed during scan; retry the scan";
        if (stat.Revision != descriptor.Revision) throw new IOException(changed);
        if (stat.Size > 64 * 1024)
        {
            PlaylistIssue(descriptor.Source, "TooLarge", "The M3U exceeds 64 KiB. Use a smaller UTF-8 disc list.");
            return null;
        }
        var bytes = new byte[stat.Size];
        stream.ReadExactly(bytes);
        if (MountedFs.Stat(stream) != stat) throw new IOException(changed);
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            PlaylistIssue(descriptor.Source, "Encoding", "The M3U is not valid UTF-8. Save the playlist as UTF-8 text.");
            return null;
        }
    }

    private static void ResolvePlaylist(ScanItem descriptor, IEnumerable<string> lines,
        Dictionary<string, ScanItem> candidates, Func<ScanItem, bool> floppyZip)
    {
        var source = descriptor.Source;
        var directory = Path.GetDirectoryName(descriptor.Relative)!;
        var amiga = HasAmigaPlaylists(descriptor.Platform);
        var limit = amiga ? MaxFloppies : MaxChds;
        var label = amiga ? "ADF, ADZ, DMS or single-floppy ZIP" : "CHD";
        var seen = new HashSet<string>();
        var discs = new JsonArray();
        var encoded = new List<string>();
        var line = 0;
        foreach (var raw in lines)
        {
            line++;
            var entry = TrimLine(raw);
            if (entry.Length == 0 || entry[0] == '#') continue;
            if (amiga && entry.StartsWith("./", StringComparison.Ordinal)) entry = entry[2..];
            if (discs.Count == limit)
            {
                PlaylistIssue(source, "TooMany", $"List at most {limit} {label} discs in the M3U.");
                return;
            }
            try
            {
                MountedFs.ValidateRelativePath(entry);
                if (Regex.IsMatch(entry, @"^[a-zA-Z][a-zA-Z0-9+.-]*:|%[a-fA-F0-9]{2}|[\p{Cc}\uFEFF]"))
                    throw new IOException("Invalid playlist path");
            }
            catch (IOException)
            {
                PlaylistIssue(source, "Path", $"M3U line {line}: use a relative, unescaped path inside the playlist directory.", line);
                return;
            }
            var ext = Extension(entry).ToLowerInvariant();
            if (!AcceptsDisc(amiga, ext))
            {
                PlaylistIssue(source, "Format", $"M3U line {line}: only {(amiga ? label : ".chd")} disc images are supported.", line);
                return;
            }
            if (!candidates.TryGetValue($"{directory}/{entry}", out var disc))
            {
                PlaylistIssue(source, "Missing", $"M3U line {line}: {label} not found. Check the exact filename, case and folders; links are not allowed.", line);
                return;
            }
            if (!seen.Add(disc.Revision))
            {
                PlaylistIssue(source, "Duplicate", $"M3U line {line}: remove the duplicate disc entry.", line);
                return;
            }
            if (amiga && (ext == ".zip" ? !floppyZip(disc) : disc.Size is 0 or > FloppyByteLimit))
            {
                PlaylistIssue(source, "Format", $"M3U line {line}: use one {label} disk, up to 11 MiB.", line);
                return;
            }
            discs.Add(new JsonObject { ["path"] = disc.Relative, ["revision"] = disc.Revision });
            encoded.Add($"{{\"path\":{MountedFs.JsonString(disc.Relative)},\"revision\":\"{disc.Revision}\"}}");
        }
        if (discs.Count < 2)
        {
            PlaylistIssue(source, "TooFew", $"List at least two different {label} discs in the M3U, in playback order.");
            return;
        }
        var tag = amiga ? "mounted-amiga-m3u-v1" : "mounted-psx-m3u-v1";
        var revision = MountedFs.Hash($"[\"{tag}\",\"{descriptor.Revision}\",[{string.Join(',', encoded)}]]");
        source["playlist"] = new JsonObject { ["discs"] = discs, ["revision"] = revision };
    }

    private static string[]? InferDiskNames(MountedRoot root, string directory, CancellationToken ct = default)
    {
        root.AssertAvailable();
        var ordered = new SortedDictionary<int, string>();
        string? identity = null;
        int? total = null;
        foreach (var (name, stat) in MountedFs.ListDirectory(root.PathFor(directory), ct))
        {
            if (!stat.IsRegular) return null;
            var ext = Extension(name).ToLowerInvariant();
            if (!IsRecognized("amiga", ext) && !IsAmigaArchiveMedia(ext)) continue;
            if (!AcceptsDisc(true, ext) || name != TrimLine(name) || name.StartsWith('#') ||
                Regex.IsMatch(name, @"[\p{Cc}\uFEFF]")) return null;
            var stem = name[..^ext.Length];
            var label = DiskLabel.Match(stem);
            if (!label.Success || label.Index == 0 || label.NextMatch().Success) return null;
            var number = int.Parse(label.Groups[1].Value, CultureInfo.InvariantCulture);
            var count = int.Parse(label.Groups[2].Value, CultureInfo.InvariantCulture);
            var set = stem[..label.Index] + "(Disk)" + stem[(label.Index + label.Length)..];
            identity ??= set;
            total ??= count;
            if (identity != set || count != total || count is < 2 or > MaxFloppies ||
                number < 1 || number > count || !ordered.TryAdd(number, name)) return null;
        }
        return ordered.Count == total ? ordered.Values.ToArray() : null;
    }

    private static Dictionary<string, bool> InspectPlaylists(MountedRoot root, Dictionary<string, ScanItem> discovered,
        Dictionary<string, bool> previousZips, CancellationToken ct)
    {
        var discs = new Dictionary<string, ScanItem>(StringComparer.Ordinal);
        var playlists = new List<ScanItem>();
        var folders = new Dictionary<string, List<ScanItem>>(StringComparer.Ordinal);
        foreach (var item in discovered.Values)
        {
            ct.ThrowIfCancellationRequested();
            var amiga = HasAmigaPlaylists(item.Platform);
            if (!amiga && item.Platform != "psx") continue;
            var ext = Extension(item.Relative).ToLowerInvariant();
            if (AcceptsDisc(amiga, ext)) discs.Add(item.Relative, item);
            else if (ext == ".m3u") playlists.Add(item);
            var directory = Path.GetDirectoryName(item.Relative)!;
            if (amiga && PlaylistPath(directory))
            {
                if (!folders.TryGetValue(directory, out var members)) folders.Add(directory, members = []);
                members.Add(item);
            }
        }

        var inspected = new Dictionary<string, bool>();
        bool CheckZip(ScanItem item)
        {
            if (!inspected.TryGetValue(item.Revision, out var valid) && !previousZips.TryGetValue(item.Revision, out valid))
                valid = IsFloppyZip(root, item.Relative, item.Revision);
            inspected[item.Revision] = valid;
            return valid;
        }

        foreach (var item in playlists)
        {
            ct.ThrowIfCancellationRequested();
            if (ReadPlaylist(root, item) is { } text)
                ResolvePlaylist(item, text.Split('\n'), discs, CheckZip);
        }
        foreach (var (directory, members) in folders)
        {
            ct.ThrowIfCancellationRequested();
            var expected = $"{directory}/{Path.GetFileName(directory)}";
            var manifests = members.Where(item => PlaylistPath(item.Relative)).ToList();
            var matching = manifests.Where(item => item.Relative.Equals(expected, StringComparison.OrdinalIgnoreCase)).ToList();
            var descriptor = matching.Count == 1 ? matching[0] : null;
            if (manifests.Count == 0 && members.Count is >= 2 and <= MaxFloppies &&
                InferDiskNames(root, directory, ct) is { } names)
            {
                var first = members[0];
                var source = NewSource(expected, "inferred", first.Source["metadata"]!.GetValue<string>());
                descriptor = new ScanItem(first.Platform, source, 0);
                ResolvePlaylist(descriptor, names, discs, CheckZip);
                if (source["playlist"] is not JsonObject playlist) continue;
                playlist["inferred"] = true;
                source["revision"] = playlist["revision"]!.GetValue<string>();
                discovered.Add(FileId("roms", expected), descriptor);
            }
            if (descriptor?.Source["playlist"]?["discs"] is not JsonArray grouped) continue;
            var parent = FileId("roms", descriptor.Relative);
            foreach (var disc in grouped)
                discs[disc!["path"]!.GetValue<string>()].Source["groupedBy"] = parent;
        }
        return inspected;
    }
}
