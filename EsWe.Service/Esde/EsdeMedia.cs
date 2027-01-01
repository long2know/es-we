using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace EsWe.Service;

internal sealed record EsdeAsset(string Kind, string Extension, byte[] Content)
{
    internal static int MaxBytes(string kind) => kind switch
    {
        "manuals" => 64 * 1024 * 1024,
        "videos" => 256 * 1024 * 1024,
        "covers" or "3dboxes" or "miximages" or "screenshots" or "marquees" => 16 * 1024 * 1024,
        _ => 0
    };

    internal bool IsValid() => Content.Length > 0 && Content.Length <= MaxBytes(Kind) &&
        EsdeIndex.MediaType(Kind, Extension) != null &&
        EsdeIndex.ValidSignature(Extension, Content.AsSpan(0, Math.Min(Content.Length, 256)));
}

internal sealed record EsdeWriteResult(string[] Written, string[] Skipped);

internal sealed partial class EsdeIndex
{
    private static readonly string[] MediaKinds = ["covers", "3dboxes", "miximages", "screenshots", "videos", "manuals", "marquees"];
    private sealed record IndexedMedia(Game Game, string Kind, MountedRoot Root, string Relative, string Revision,
        bool Overlay, IndexedMedia? Source);
    private readonly Dictionary<string, IndexedMedia> mediaFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<(string FileId, string Kind), string?> overlayTargets = [];

    internal string? RomId(string fileId) => mediaFiles.GetValueOrDefault(fileId)?.Game.FileId;

    internal bool Matches(string fileId, JsonObject source) =>
        mediaFiles.TryGetValue(fileId, out var media) &&
        source["groupedBy"] == null &&
        source["path"]?.GetValue<string>() == media.Game.Path &&
        source["revision"]?.GetValue<string>() == media.Game.Revision &&
        source["playlist"]?["revision"]?.GetValue<string>() == media.Game.PlaylistRevision &&
        source["esde"]?["media"] is JsonArray files &&
        files.Any(file => file?["fileId"]?.GetValue<string>() == fileId && file["kind"]?.GetValue<string>() == media.Kind);

    internal MountedFile? Resolve(string fileId)
    {
        if (!mediaFiles.TryGetValue(fileId, out var media))
            return null;
        try
        {
            return CheckMedia(media.Root, media.Kind, media.Relative, media.Revision);
        }
        catch (Exception error) when (SourceError(error))
        {
            throw new ApiError(503, "ES-DE media unavailable or unsafe; rescan required");
        }
    }

    private static string MediaId(MountedRoot root, Game game, string relative, string revision)
    {
        string?[] key = [root.Identity, game.FileId, game.Revision, game.PlaylistRevision, relative, revision];
        var digest = MountedFs.Hash("[" + string.Join(',', key.Select(MountedFs.JsonString)) + "]");
        return $"mounted/esde/{digest}{Path.GetExtension(relative).ToLowerInvariant()}";
    }

    internal static string? MediaType(string kind, string extension) => kind switch
    {
        "manuals" => extension == ".pdf" ? "application/pdf" : null,
        "videos" => extension switch { ".mp4" => "video/mp4", ".webm" => "video/webm", _ => null },
        _ => extension switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".webp" => "image/webp",
            _ => null
        }
    };

    internal static bool ValidSignature(string extension, ReadOnlySpan<byte> bytes) => extension switch
    {
        ".jpg" or ".jpeg" => bytes is [0xff, 0xd8, 0xff, ..],
        ".png" => bytes is [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, ..],
        ".webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
        ".mp4" => bytes.Length >= 12 && Regex.IsMatch(Encoding.Latin1.GetString(bytes[4..12]),
            @"^ftyp(?:isom|iso[2-9]|mp4[12]|avc1|M4V |dash)$"),
        ".webm" => bytes is [0x1a, 0x45, 0xdf, 0xa3, ..] && bytes.IndexOf("webm"u8) >= 0,
        ".pdf" => bytes.StartsWith("%PDF-"u8),
        _ => false
    };

    private static MountedFile CheckMedia(MountedRoot root, string kind, string relative, string? expected = null)
    {
        using var stream = root.Open(relative);
        var stat = MountedFs.Stat(stream);
        var revision = stat.Revision;
        if (expected != null && expected != revision)
            throw new ApiError(409, "ES-DE media changed; rescan the mounted library");
        Span<byte> header = stackalloc byte[256];
        var count = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        var extension = Path.GetExtension(relative).ToLowerInvariant();
        if (stat.Links != 1 || MountedFs.Stat(stream) != stat ||
            root.MountId != null && stat.Size > EsdeAsset.MaxBytes(kind) ||
            MediaType(kind, extension) is not { } type || !ValidSignature(extension, header[..count]))
            throw new InvalidDataException("Invalid ES-DE media");
        return new MountedFile(root.PathFor(relative), revision, type) { Root = root };
    }

    internal string MediaTarget(string fileId, string system, string stem, EsdeAsset asset)
    {
        var path = $"{system}/{asset.Kind}/{stem}";
        if (overlayTargets.TryGetValue((fileId, asset.Kind), out var target))
            path = target ?? throw new InvalidDataException("Ambiguous ES-DE media target");
        return path + asset.Extension;
    }

    private void MatchMedia(MountedRoot? source, MountedRoot? overlay, SystemGames system, CancellationToken ct)
    {
        // Only descend into folders that can lead to a unique title.
        var directories = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (relative, game) in system.Stems)
        {
            ct.ThrowIfCancellationRequested();
            if (game == null)
                continue;
            var folder = Path.GetDirectoryName(relative);
            while (!string.IsNullOrEmpty(folder) && directories.Add(folder))
                folder = Path.GetDirectoryName(folder);
        }

        var invalid = false;
        foreach (var kind in MediaKinds)
        {
            var selected = new Dictionary<Game, IndexedMedia>();
            if (source != null) Collect(source, kind, false, selected);
            if (overlay != null) Collect(overlay, kind, true, selected);
            foreach (var (game, file) in selected)
            {
                ct.ThrowIfCancellationRequested();
                var id = MediaId(file.Root, game, file.Relative, file.Revision);
                mediaFiles[id] = file;
                var media = Entry(game)["media"] ??= new JsonArray();
                media.AsArray().Add(new JsonObject { ["fileId"] = id, ["kind"] = kind });
            }
        }
        if (invalid)
            warnings.Add($"ES-DE {system.Name}: skipped invalid or unreadable media");

        void Collect(MountedRoot root, string kind, bool isOverlay, Dictionary<Game, IndexedMedia> selected)
        {
            var matches = new Dictionary<Game, string?>();
            var pending = new Stack<string>();
            pending.Push("");
            while (pending.TryPop(out var directory))
            {
                ct.ThrowIfCancellationRequested();
                var prefix = directory == "" ? "" : directory + "/";
                var folder = $"{system.Name}/{kind}" + (directory == "" ? "" : "/" + directory);
                try
                {
                    root.AssertAvailable();
                    var path = root.PathFor(folder);
                    if (isOverlay) root.CheckMount(MountedFs.Stat(path));
                    foreach (var (name, stat) in MountedFs.ListDirectory(path, ct))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (stat.IsDirectory && directories.Contains(prefix + name))
                            pending.Push(prefix + name);
                        else if (stat.IsRegular &&
                            system.Stems.GetValueOrDefault(prefix + Path.GetFileNameWithoutExtension(name)) is { } game &&
                            MediaType(kind, Path.GetExtension(name).ToLowerInvariant()) != null)
                            AddUnique(matches, game, $"{folder}/{name}");
                    }
                }
                catch (Exception error) when (SourceError(error))
                {
                    if (error is not (FileNotFoundException or DirectoryNotFoundException))
                        invalid = true;
                }
            }

            foreach (var (game, relative) in matches)
            {
                ct.ThrowIfCancellationRequested();
                if (isOverlay) overlayTargets[(game.FileId, kind)] = relative == null ? null : Stem(relative);
                if (relative == null)
                    continue;
                try
                {
                    var file = CheckMedia(root, kind, relative);
                    selected[game] = new(game, kind, root, relative, file.Revision, isOverlay,
                        selected.GetValueOrDefault(game));
                }
                catch (Exception error) when (SourceError(error))
                {
                    invalid = true;
                }
            }
        }
    }
}
