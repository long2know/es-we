using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Xml;

namespace EsWe.Service;

internal sealed partial class EsdeIndex(EsWeOptions options)
{
    private sealed record Game(string FileId, string Path, string Revision, string? PlaylistRevision);
    private sealed record IndexedGamelist(string Revision, List<Game> Games);

    private sealed class SystemGames(string name, string platform)
    {
        internal string Name { get; } = name;
        internal string Platform { get; } = platform;
        internal Dictionary<string, Game?> Paths { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Game?> Stems { get; } = new(StringComparer.Ordinal);

        internal void Add(string relative, Game? game)
        {
            AddUnique(Paths, relative, game);
            AddUnique(Stems, Stem(relative), game);
        }
    }

    private readonly Roots roots = StartupRoots.GetValue(options, Configure);
    private readonly List<string> warnings = [];
    private readonly Dictionary<string, JsonObject> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IndexedGamelist> gamelists = new(StringComparer.Ordinal);

    internal IReadOnlyList<string> Warnings => warnings;
    internal JsonObject? Lookup(string relativeRomPath) => entries.GetValueOrDefault(relativeRomPath)?.DeepClone().AsObject();

    private JsonObject Entry(Game game)
    {
        if (!entries.TryGetValue(game.Path, out var entry))
            entries[game.Path] = entry = new JsonObject();
        return entry;
    }

    private static bool SourceError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or XmlException;

    private static string Stem(string path) => path[..^Path.GetExtension(path).Length];
    private static bool Playlist(string path) => Path.GetExtension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase);

    // Null means a collision or a grouped disk, not an unseen key.
    private static void AddUnique<TKey, TValue>(Dictionary<TKey, TValue?> map, TKey key, TValue? value)
        where TKey : notnull where TValue : class
    {
        if (!map.TryAdd(key, value))
            map[key] = null;
    }

    internal void Scan(IEnumerable<(string FileId, string Platform, JsonObject Source)> discovered)
    {
        var lists = Available(roots.Gamelists, "gamelists");
        var media = Available(roots.Media, "media");
        if (lists == null && media == null)
            return;

        var systems = new Dictionary<string, SystemGames>(StringComparer.Ordinal);
        foreach (var (fileId, platform, source) in discovered)
        {
            var path = source["path"]!.GetValue<string>();
            var separator = path.IndexOf('/');
            var name = path[..separator];
            var relative = path[(separator + 1)..];
            if (!systems.TryGetValue(name, out var system))
                systems[name] = system = new SystemGames(name, platform);
            var game = source["groupedBy"] != null ? null : new Game(fileId, path,
                source["revision"]!.GetValue<string>(), source["playlist"]?["revision"]?.GetValue<string>());
            system.Add(relative, game);
            if (game?.PlaylistRevision != null && Path.GetDirectoryName(relative) is { Length: > 0 } folder &&
                Path.GetFileName(folder).Equals(Path.GetFileName(relative), StringComparison.OrdinalIgnoreCase))
                system.Add(folder, game);
        }

        foreach (var system in systems.Values)
        {
            if (lists != null)
                MatchMetadata(lists, system);
            if (media != null)
                MatchMedia(media, system);
        }
    }

    private void MatchMetadata(MountedRoot root, SystemGames system)
    {
        var exact = new Dictionary<Game, JsonObject?>();
        var converted = new Dictionary<Game, JsonObject?>();
        void Match(string relative, JsonObject metadata)
        {
            if (system.Paths.TryGetValue(relative, out var game))
            {
                if (game != null)
                    AddUnique(exact, game, metadata);
            }
            else if (!Playlist(relative) && system.Stems.GetValueOrDefault(Stem(relative)) is { } candidate &&
                !Playlist(candidate.Path) && MountedLibrary.IsRecognized(system.Platform, Path.GetExtension(relative)))
                AddUnique(converted, candidate, metadata);
        }

        string revision;
        try
        {
            using var stream = root.Open($"{system.Name}/gamelist.xml");
            var stat = MountedFs.Stat(stream);
            if (stat.Links != 1)
                throw new InvalidDataException("Linked ES-DE gamelist");
            revision = stat.Revision;
            EsdeGamelist.Read(stream, Match);
            if (MountedFs.Stat(stream).Revision != revision)
                throw new InvalidDataException("ES-DE gamelist changed during scan");
        }
        catch (Exception error) when (SourceError(error))
        {
            if (error is not (FileNotFoundException or DirectoryNotFoundException))
                warnings.Add($"ES-DE {system.Name}: skipped invalid or unreadable gamelist");
            return;
        }

        // A duplicate exact match also overrides (and suppresses) a converted match.
        foreach (var (game, metadata) in exact)
            converted[game] = metadata;
        var matched = new List<Game>();
        foreach (var (game, metadata) in converted)
        {
            if (metadata is not { Count: > 0 })
                continue;
            Entry(game)["metadata"] = metadata;
            matched.Add(game);
        }
        if (matched.Count > 0)
            gamelists[system.Name] = new(revision, matched);
    }

    internal MountedFile Gamelist(string system, IEnumerable<string>? visible = null)
    {
        if (roots.Gamelists == null || !gamelists.TryGetValue(system, out var list))
            throw new ApiError(404, "Mounted gamelist not found");
        var allowed = visible?.ToHashSet(StringComparer.Ordinal);
        var games = list.Games.Where(game => allowed == null || allowed.Contains(game.FileId)).ToArray();
        if (games.Length == 0)
            throw new ApiError(404, "Mounted gamelist not found");

        try
        {
            using var stream = roots.Gamelists.Open($"{system}/gamelist.xml");
            var stat = MountedFs.Stat(stream);
            if (stat.Links != 1 || stat.Revision != list.Revision)
                throw new ApiError(409, "ES-DE gamelist changed; rescan the mounted library");
        }
        catch (Exception error) when (SourceError(error))
        {
            throw new ApiError(503, "ES-DE gamelist unavailable or unsafe; rescan required");
        }

        // Never serve the original XML: it can contain private activity and host paths.
        var content = EsdeGamelist.Write(games.Select(game =>
            (game.Path[(system.Length + 1)..], entries[game.Path]["metadata"]!.AsObject())));
        return new MountedFile("gamelist.xml", Convert.ToHexStringLower(SHA256.HashData(content)), "application/xml", content);
    }
}
