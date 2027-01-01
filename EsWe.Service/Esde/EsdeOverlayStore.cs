using Microsoft.Win32.SafeHandles;

namespace EsWe.Service;

internal sealed class EsdeOverlayStore(EsWeOptions options)
{
    internal const string Lists = "gamelists";
    internal const string Media = "downloaded_media";
    internal const string DefaultSourceMedia = "/app/emulation/storage/downloaded_media";

    private readonly string directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.DataDirectory));
    private MountedRoot? data;

    internal static bool SafePath(string value) =>
        value.Length <= 4094 && EsdeGamelist.GamePath(value) == value && !value.Contains(':') &&
        !value.Split('/').Any(part => part.EndsWith(' ') || part.EndsWith('.'));

    private MountedRoot Data(string folder)
    {
        if (folder is not (Lists or Media)) throw new InvalidDataException();
        var path = Path.Join(directory, folder);
        var storage = MountedFs.Canonical(options.StorageDirectory == "" ? Path.Join(directory, "storage") :
            options.StorageDirectory, allowMissing: true);
        var sourceMedia = options.EsdeMediaDirectory == "" ? DefaultSourceMedia : options.EsdeMediaDirectory;
        if (MountedFs.Contains(path, storage) || MountedFs.Contains(storage, path) ||
            MountedFs.Contains(path, sourceMedia) || MountedFs.Contains(sourceMedia, path) ||
            options.DatabasePath != "" && MountedFs.Contains(path, MountedFs.Canonical(options.DatabasePath, allowMissing: true)))
            throw new IOException("ES-DE overlay overlaps application storage");

        using var handle = MountedFs.OpenDirectory(directory);
        var stat = MountedFs.Stat(handle);
        var root = new MountedRoot(directory, stat.Identity) { MountId = stat.MountId };
        if ((Interlocked.CompareExchange(ref data, root, null) ?? root) != root)
            throw new IOException("ES-DE data directory changed");
        return root;
    }

    internal MountedRoot? Root(string folder)
    {
        try
        {
            var root = Data(folder);
            var path = root.PathFor(folder);
            using var handle = MountedFs.OpenDirectory(path);
            var stat = MountedFs.Stat(handle);
            root.CheckMount(stat);
            return new MountedRoot(path, stat.Identity) { MountId = root.MountId };
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    internal Output Open(string folder, string relative, string? kind = null)
    {
        if (!SafePath(relative)) throw new InvalidDataException();
        var root = Data(folder);
        var path = root.PathFor($"{folder}/{relative}");
        var parentPath = Path.GetDirectoryName(path)!;
        using var handle = Pin(parentPath);
        var pinned = MountedFs.Stat(handle);
        var name = Path.GetFileName(relative);
        var original = name;
        if (kind != null)
        {
            var stem = Path.GetFileNameWithoutExtension(name);
            var candidates = Directory.EnumerateFileSystemEntries($"/proc/self/fd/{handle.DangerousGetHandle()}")
                .Select(Path.GetFileName)
                .Where(file => Path.GetFileNameWithoutExtension(file) == stem &&
                    EsdeIndex.MediaType(kind, Path.GetExtension(file!).ToLowerInvariant()) != null)
                .Take(2).ToArray();
            if (candidates.Length > 1) throw new InvalidDataException("Ambiguous ES-DE media");
            if (candidates.Length == 1)
            {
                original = candidates[0]!;
                if (EsdeIndex.MediaType(kind, Path.GetExtension(original).ToLowerInvariant()) ==
                    EsdeIndex.MediaType(kind, Path.GetExtension(name)))
                    name = original;
            }
        }
        return new Output(root, parentPath, pinned, original, name);

        // Resolve each newly-created component through its pinned, no-follow parent.
        SafeFileHandle Pin(string target)
        {
            SafeFileHandle pin;
            try
            {
                pin = MountedFs.OpenDirectory(target);
            }
            catch (FileNotFoundException) when (target != directory)
            {
                using var parent = Pin(Path.GetDirectoryName(target)!);
                Directory.CreateDirectory($"/proc/self/fd/{parent.DangerousGetHandle()}/{Path.GetFileName(target)}");
                pin = MountedFs.OpenDirectory(target);
            }
            try
            {
                root.CheckMount(MountedFs.Stat(pin));
                return pin;
            }
            catch
            {
                pin.Dispose();
                throw;
            }
        }
    }

    internal sealed class Output : IDisposable
    {
        private readonly MountedRoot root;
        private readonly string parentPath;
        private readonly string originalPath;
        private readonly SafeFileHandle handle;
        private readonly MountedStat parent;
        private readonly string original;
        private readonly string destination;
        private readonly MountedStat? previous;
        private string? staging;
        private MountedStat staged;

        internal Output(MountedRoot root, string parentPath, MountedStat parent, string originalName, string name)
        {
            this.root = root;
            this.parentPath = parentPath;
            this.parent = parent;
            originalPath = Path.Join(parentPath, originalName);
            handle = MountedFs.OpenDirectory(parentPath);
            try
            {
                if (MountedFs.Stat(handle) != parent) throw Changed();
                var pinned = $"/proc/self/fd/{handle.DangerousGetHandle()}";
                original = Path.Join(pinned, originalName);
                destination = Path.Join(pinned, name);
                previous = Inspect(original);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }

        private static ApiError Changed() => new(409, "ES-DE overlay changed; rescan the mounted library");

        private MountedStat? Inspect(string path)
        {
            try
            {
                var stat = MountedFs.Stat(path);
                root.CheckMount(stat);
                if (!stat.IsRegular || stat.Links != 1 || !stat.Readable)
                    throw new IOException("Unsafe ES-DE overlay target");
                return stat;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        internal bool Exists => previous != null;

        internal void Read(Action<FileStream> read)
        {
            if (!Exists) return;
            using var stream = MountedFs.OpenRead(originalPath);
            if (MountedFs.Stat(stream) != previous) throw Changed();
            read(stream);
            if (MountedFs.Stat(stream) != previous) throw Changed();
        }

        internal async Task StageAsync(byte[] content, CancellationToken ct)
        {
            root.AssertAvailable();
            ct.ThrowIfCancellationRequested();
            var path = Path.Join(Path.GetDirectoryName(destination), $".{Guid.NewGuid():N}.pending");
            var settings = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.Asynchronous | FileOptions.SequentialScan
            };
            if (!OperatingSystem.IsWindows())
                settings.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using var stream = new FileStream(path, settings);
            staging = path;
            await stream.WriteAsync(content, ct);
            await stream.FlushAsync(ct);
            staged = MountedFs.Stat(stream);
        }

        internal void Validate()
        {
            root.AssertAvailable();
            using var current = MountedFs.OpenDirectory(parentPath);
            var stat = MountedFs.Stat(current);
            root.CheckMount(stat);
            if (stat.Identity != parent.Identity || Inspect(original) != previous || Inspect(staging!) != staged ||
                original != destination && Inspect(destination) != null)
                throw Changed();
        }

        internal void Commit()
        {
            File.Move(staging!, destination, overwrite: original == destination && Exists);
            staging = null;
            if (original == destination || !Exists) return;
            try
            {
                File.Delete(original);
            }
            catch
            {
                File.Delete(destination);
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                if (staging != null) File.Delete(staging);
            }
            finally
            {
                handle.Dispose();
            }
        }
    }
}
