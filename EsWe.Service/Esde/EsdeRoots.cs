using System.Runtime.CompilerServices;

namespace EsWe.Service;

internal sealed partial class EsdeIndex
{
    // A missing conventional bind stays disabled until restart. A replacement
    // mount must not silently take the place of one validated at startup.
    private sealed record Roots(MountedRoot? Gamelists, MountedRoot? Media, EsdeOverlayStore Overlay);
    private static readonly ConditionalWeakTable<EsWeOptions, Roots> StartupRoots = new();

    internal static void ValidateRoots(EsWeOptions options) => StartupRoots.GetValue(options, Configure);

    private static Roots Configure(EsWeOptions options)
    {
        var overlay = new EsdeOverlayStore(options);
        if (MountedSources.From(options) is not { } mounted)
            return new(null, null, overlay);

        var data = MountedFs.Canonical(options.DataDirectory, allowMissing: true);
        var storage = MountedFs.Canonical(options.StorageDirectory.Length == 0
            ? Path.Join(data, "storage") : options.StorageDirectory, allowMissing: true);
        var database = options.DatabasePath.Length == 0 ? data :
            MountedFs.Canonical(Path.GetDirectoryName(Path.GetFullPath(options.DatabasePath))!, allowMissing: true);
        var sources = new List<MountedRoot> { mounted.Roms };
        if (mounted.Bios != null)
            sources.Add(mounted.Bios);

        MountedRoot? Validate(string configured, string conventional, bool allowDataChild = false)
        {
            var useDefault = string.IsNullOrEmpty(configured);
            var path = useDefault ? conventional : configured;
            try
            {
                var writable = new List<string> { storage };
                if (!allowDataChild || Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) != conventional)
                    writable.Add(data);
                if (database != data)
                    writable.Add(database);
                var root = MountedRoot.Create(path, writable);
                if (root.Directory != Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
                    throw new InvalidOperationException("Symbolic links are not allowed in ES-DE source directories");
                if (sources.Any(source => source.Identity == root.Identity ||
                    MountedFs.Contains(root.Directory, source.Directory) || MountedFs.Contains(source.Directory, root.Directory)))
                    throw new InvalidOperationException("Mounted ROM, BIOS and ES-DE directories must be disjoint");
                sources.Add(root);
                return root;
            }
            catch (Exception error) when (useDefault && (SourceError(error) || error is InvalidOperationException))
            {
                return null;
            }
        }

        var gamelists = Validate(options.EsdeGamelistsDirectory,
            Path.GetFullPath(Path.Combine(options.DataDirectory, "esde-gamelists")), allowDataChild: true);
        var media = Validate(options.EsdeMediaDirectory, EsdeOverlayStore.DefaultSourceMedia);
        return new(gamelists, media, overlay);
    }

    internal EsdeOverlayStore Overlay => roots.Overlay;

    private MountedRoot? OverlayRoot(string folder)
    {
        try
        {
            return Overlay.Root(folder);
        }
        catch (Exception error) when (SourceError(error))
        {
            warnings.Add($"ES-DE {folder} overlay unavailable or unsafe; skipped this scan");
            return null;
        }
    }

    private MountedRoot? Available(MountedRoot? root, string label)
    {
        if (root == null)
            return null;
        try
        {
            root.AssertAvailable();
            MountedFs.AssertDirectory(root.Directory);
            return root;
        }
        catch (Exception error) when (SourceError(error))
        {
            warnings.Add($"ES-DE {label} unavailable; skipped this scan");
            return null;
        }
    }
}
