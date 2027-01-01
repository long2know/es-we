using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml;

namespace EsWe.Service;

internal sealed partial class EsdeIndex(EsWeOptions options)
{
    private sealed record Game(string FileId, string Path, string Revision, string? PlaylistRevision, bool Inferred);
    private sealed record MetadataMatch(string Relative, JsonObject Fields);
    private sealed record Layer(MountedRoot Root, string Revision, Dictionary<Game, MetadataMatch?> Matches);
    private sealed record IndexedGamelist(Layer? Source, Layer? Overlay, HashSet<Game> Games);

    private sealed class SystemGames(string name, string platform)
    {
        internal string Name { get; } = name;
        internal string Platform { get; } = platform;
        internal Dictionary<string, Game?> Paths { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Game?> Stems { get; } = new(StringComparer.Ordinal);
        internal Dictionary<(string FileId, string Kind), string?> SavedMedia { get; } = [];

        internal void Add(string relative, Game? game)
        {
            AddUnique(Paths, relative, game);
            AddUnique(Stems, Stem(relative), game);
        }

        internal void AddSavedMedia(string fileId, JsonObject source)
        {
            if (source["esde"] is not JsonObject esde || esde["media"] is not JsonArray files ||
                files.Count > MediaKinds.Length) return;
            foreach (var item in files)
                if (item is JsonObject { Count: 2 } file &&
                    file["kind"] is JsonValue kind && kind.TryGetValue<string>(out var name) &&
                    file["fileId"] is JsonValue id && id.TryGetValue<string>(out var value))
                    AddUnique(SavedMedia, (fileId, name), value);
        }
    }

    private readonly Roots roots = StartupRoots.GetValue(options, Configure);
    private readonly List<string> warnings = [];
    private readonly Dictionary<string, JsonObject> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IndexedGamelist> gamelists = new(StringComparer.Ordinal);
    private readonly HashSet<string> ambiguousStems = new(StringComparer.Ordinal);

    internal IReadOnlyList<string> Warnings => warnings;
    internal JsonObject? Lookup(string relativeRomPath) => entries.GetValueOrDefault(relativeRomPath)?.DeepClone().AsObject();

    private JsonObject Entry(Game game)
    {
        if (!entries.TryGetValue(game.Path, out var entry))
            entries[game.Path] = entry = new JsonObject();
        return entry;
    }

    internal static bool SourceError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or XmlException;

    private static string Stem(string path) => path[..^Path.GetExtension(path).Length];
    private static bool Playlist(string path) => Path.GetExtension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase);
    private static Game GameFor(string fileId, JsonObject source) => new(fileId, source["path"]!.GetValue<string>(),
        source["revision"]!.GetValue<string>(), source["playlist"]?["revision"]?.GetValue<string>(),
        source["playlist"]?["inferred"]?.GetValue<bool>() == true);

    private static string DesktopPath(Game game)
    {
        var relative = game.Path[(game.Path.IndexOf('/') + 1)..];
        return game.Inferred ? Path.GetDirectoryName(relative)! : relative;
    }

    // Null means a collision or a grouped disk, not an unseen key.
    private static void AddUnique<TKey, TValue>(Dictionary<TKey, TValue?> map, TKey key, TValue? value)
        where TKey : notnull where TValue : class
    {
        if (!map.TryAdd(key, value))
            map[key] = null;
    }

    internal void Scan(IEnumerable<(string FileId, string Platform, JsonObject Source)> discovered,
        CancellationToken ct = default, Action<int, int>? progress = null)
    {
        ct.ThrowIfCancellationRequested();
        var lists = Available(roots.Gamelists, "gamelists");
        var media = Available(roots.Media, "media");
        var overlayLists = OverlayRoot(EsdeOverlayStore.Lists);
        var overlayMedia = OverlayRoot(EsdeOverlayStore.Media);

        var systems = new Dictionary<string, SystemGames>(StringComparer.Ordinal);
        foreach (var (fileId, platform, source) in discovered)
        {
            ct.ThrowIfCancellationRequested();
            var path = source["path"]!.GetValue<string>();
            var separator = path.IndexOf('/');
            var name = path[..separator];
            var relative = path[(separator + 1)..];
            if (!systems.TryGetValue(name, out var system))
                systems[name] = system = new SystemGames(name, platform);
            var game = source["groupedBy"] != null ? null : GameFor(fileId, source);
            system.Add(relative, game);
            if (game != null) system.AddSavedMedia(fileId, source);
            if (game?.PlaylistRevision != null && Path.GetDirectoryName(relative) is { Length: > 0 } folder &&
                Path.GetFileName(folder).Equals(Path.GetFileName(relative), StringComparison.OrdinalIgnoreCase))
                system.Add(folder, game);
        }

        var processed = 0;
        progress?.Invoke(processed, systems.Count);
        foreach (var system in systems.Values)
        {
            ct.ThrowIfCancellationRequested();
            var source = lists == null ? null : MatchMetadata(lists, system, ct);
            var overlay = overlayLists == null ? null : MatchMetadata(overlayLists, system, ct);
            if (source != null || overlay != null)
                MergeMetadata(system.Name, source, overlay, ct);

            // ES-DE also accepts the complete playlist filename as a media stem.
            foreach (var (relative, game) in system.Paths)
                if (game?.PlaylistRevision != null) AddUnique(system.Stems, relative, game);
            foreach (var (stem, game) in system.Stems)
                if (game == null) ambiguousStems.Add($"{system.Name}/{stem}");
            if (media != null || overlayMedia != null)
                MatchMedia(media, overlayMedia, system, ct);
            progress?.Invoke(++processed, systems.Count);
        }
    }

    private Layer? MatchMetadata(MountedRoot root, SystemGames system, CancellationToken ct)
    {
        var exact = new Dictionary<Game, MetadataMatch?>();
        var converted = new Dictionary<Game, MetadataMatch?>();
        void Match(string relative, JsonObject metadata)
        {
            if (system.Paths.TryGetValue(relative, out var game))
            {
                if (game != null)
                    AddUnique(exact, game, new MetadataMatch(relative, metadata));
            }
            else if (!Playlist(relative) && system.Stems.GetValueOrDefault(Stem(relative)) is { } candidate &&
                !Playlist(candidate.Path) && MountedLibrary.IsRecognized(system.Platform, Path.GetExtension(relative)))
                AddUnique(converted, candidate, new MetadataMatch(relative, metadata));
        }

        string revision;
        try
        {
            using var stream = root.Open($"{system.Name}/gamelist.xml");
            var stat = MountedFs.Stat(stream);
            if (stat.Links != 1)
                throw new InvalidDataException("Linked ES-DE gamelist");
            revision = stat.Revision;
            EsdeGamelist.Read(stream, Match, ct);
            if (MountedFs.Stat(stream).Revision != revision)
                throw new InvalidDataException("ES-DE gamelist changed during scan");
        }
        catch (Exception error) when (SourceError(error))
        {
            if (error is not (FileNotFoundException or DirectoryNotFoundException))
                warnings.Add($"ES-DE {system.Name}: skipped invalid or unreadable gamelist");
            return null;
        }

        // A duplicate exact match also overrides (and suppresses) a converted match.
        foreach (var (game, metadata) in exact)
            converted[game] = metadata;
        return new Layer(root, revision, converted);
    }

    private void MergeMetadata(string system, Layer? source, Layer? overlay, CancellationToken ct)
    {
        var games = new HashSet<Game>();
        foreach (var layer in new[] { source, overlay })
        {
            if (layer == null) continue;
            foreach (var (game, match) in layer.Matches)
            {
                ct.ThrowIfCancellationRequested();
                if (match is not { Fields.Count: > 0 }) continue;
                var entry = Entry(game);
                if (entry["metadata"] is JsonObject fallback)
                {
                    var merged = fallback.DeepClone().AsObject();
                    foreach (var (key, value) in match.Fields) merged[key] = value?.DeepClone();
                    entry["metadata"] = merged;
                }
                else entry["metadata"] = match.Fields;
                games.Add(game);
            }
        }
        gamelists[system] = new(source, overlay, games);
    }

    internal (string System, string Relative, string Stem) WriteTarget(string fileId, JsonObject source,
        bool metadata, bool media)
    {
        var game = GameFor(fileId, source);
        var system = game.Path[..game.Path.IndexOf('/')];
        var relative = DesktopPath(game);
        var stem = Stem(relative);
        if (!EsdeOverlayStore.SafePath(relative) || media && ambiguousStems.Contains($"{system}/{stem}"))
            throw new InvalidDataException("Unsafe or ambiguous ES-DE target");
        if (metadata && gamelists.TryGetValue(system, out var list))
        {
            AssertCurrent(system, list.Source);
            if (list.Overlay != null && list.Overlay.Matches.TryGetValue(game, out var match))
                relative = match?.Relative ?? throw new InvalidDataException("Ambiguous ES-DE game");
        }
        return (system, relative, stem);
    }

    private static void AssertCurrent(string system, Layer? layer)
    {
        if (layer == null) return;
        try
        {
            using var stream = layer.Root.Open($"{system}/gamelist.xml");
            var stat = MountedFs.Stat(stream);
            if (stat.Links != 1 || stat.Revision != layer.Revision)
                throw new ApiError(409, "ES-DE gamelist changed; rescan the mounted library");
        }
        catch (Exception error) when (SourceError(error))
        {
            throw new ApiError(503, "ES-DE gamelist unavailable or unsafe; rescan required");
        }
    }

    internal MountedFile Gamelist(string system, IEnumerable<string>? visible = null)
    {
        if (!gamelists.TryGetValue(system, out var list))
            throw new ApiError(404, "Mounted gamelist not found");
        var allowed = visible?.ToHashSet(StringComparer.Ordinal);
        var games = list.Games.Where(game => allowed == null || allowed.Contains(game.FileId)).ToArray();
        if (games.Length == 0)
            throw new ApiError(404, "Mounted gamelist not found");
        AssertCurrent(system, list.Source);
        AssertCurrent(system, list.Overlay);

        // Never serve the original XML: it can contain private activity and host paths.
        var content = Project(games);
        return new MountedFile("gamelist.xml", Convert.ToHexStringLower(SHA256.HashData(content)), "application/xml", content);
    }

    private byte[] Project(IEnumerable<Game> games) => EsdeGamelist.Write(games.Select(game =>
        (DesktopPath(game), entries[game.Path]["metadata"]!.AsObject())));
}
