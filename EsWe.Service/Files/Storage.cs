using Microsoft.Win32.SafeHandles;

namespace EsWe.Service;

internal static class Storage
{
    internal static bool ValidId(string id) =>
        !string.IsNullOrEmpty(id) && !id.Any(char.IsControl) && id.IndexOfAny(['\\', '%', ':']) < 0 &&
        id.Split('/').All(part => part is not ("" or "." or "..") &&
            (!OperatingSystem.IsWindows() || !part.EndsWith('.') && !part.EndsWith(' ')));

    internal static string PathFor(EsWeOptions options, string fileId)
    {
        if (!ValidId(fileId) ||
            fileId.Split('/', 2) is not ["roms" or "states" or "attachments" or "bioses" or "metadata", _])
            throw new ApiError(400, "Invalid or read-only storage ID");

        var root = Path.GetFullPath(options.StorageDirectory == ""
            ? Path.Join(options.DataDirectory, "storage") : options.StorageDirectory);
        if (options.EnableSharedRomLibrary)
        {
            foreach (var source in new[] { options.SharedRomDirectory, options.SharedBiosDirectory,
                options.EsdeGamelistsDirectory, options.EsdeMediaDirectory })
            {
                if (source != "" && (MountedFs.Contains(root, source) || MountedFs.Contains(source, root)))
                    throw new ApiError(400, "Writable storage overlaps a mounted source");
            }
        }

        var path = Path.GetFullPath(Path.Join(root, fileId));
        var current = Path.GetPathRoot(path)!;
        try
        {
            foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar))
            {
                current = Path.Join(current, part);
                CheckEntry(current, directory: current != path);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // New IDs need not have an existing parent yet.
        }
        return path;
    }

    private static void CheckEntry(string path, bool directory)
    {
        if (OperatingSystem.IsLinux())
        {
            var stat = MountedFs.Stat(path);
            if (directory ? stat.IsDirectory : stat.IsRegular && stat.Links == 1)
                return;
        }
        else
        {
            var attributes = File.GetAttributes(path);
            if (!attributes.HasFlag(FileAttributes.ReparsePoint) && attributes.HasFlag(FileAttributes.Directory) == directory)
                return;
        }
        throw new ApiError(400, "Unsafe or linked storage path");
    }

    internal static (FileStream Stream, string Revision) OpenRead(EsWeOptions options, string fileId)
    {
        var path = PathFor(options, fileId);
        var file = OperatingSystem.IsLinux() ? MountedFs.OpenRead(path) : File.OpenRead(path);
        try
        {
            if (!OperatingSystem.IsLinux())
                return (file, $"{file.Length:x}-{File.GetLastWriteTimeUtc(file.SafeFileHandle).Ticks:x}");

            var stat = MountedFs.Stat(file);
            if (stat.Links != 1)
                throw new ApiError(404, "File not found");
            return (file, stat.Revision);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // Keep writes, renames and deletes relative to the same directory even if a
    // component of the configured path is replaced while a request is in flight.
    private static string PinnedPath(SafeFileHandle? parent, string path) =>
        parent is null ? path : $"/proc/self/fd/{parent.DangerousGetHandle()}/{Path.GetFileName(path)}";

    private static SafeFileHandle? PinDirectory(string path, bool create)
    {
        if (!OperatingSystem.IsLinux())
        {
            if (create) Directory.CreateDirectory(path);
            return null;
        }
        if (path == "/")
            return null;

        try
        {
            return MountedFs.OpenDirectory(path);
        }
        catch (FileNotFoundException) when (create)
        {
            using var parent = PinDirectory(Path.GetDirectoryName(path)!, create: true);
            Directory.CreateDirectory(PinnedPath(parent, path));
            return MountedFs.OpenDirectory(path);
        }
    }

    internal static async Task PutAsync(EsWeOptions options, string fileId, Stream data, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var path = PathFor(options, fileId);
        using var parent = PinDirectory(Path.GetDirectoryName(path)!, create: true);
        var target = PinnedPath(parent, path);
        var staging = Path.Join(Path.GetDirectoryName(target), $".{Guid.NewGuid():N}.upload");
        var create = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows())
            create.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var output = new FileStream(staging, create);
        try
        {
            await using (output)
            {
                await data.CopyToAsync(output, 64 * 1024, ct);
                await output.FlushAsync(ct);
            }
            ct.ThrowIfCancellationRequested();
            try
            {
                CheckEntry(target, directory: false);
            }
            catch (FileNotFoundException) { }
            File.Move(staging, target, overwrite: true);
        }
        catch
        {
            File.Delete(staging);
            throw;
        }
    }

    internal static void Delete(EsWeOptions options, string fileId)
    {
        var path = PathFor(options, fileId);
        try
        {
            using var parent = PinDirectory(Path.GetDirectoryName(path)!, create: false);
            var target = PinnedPath(parent, path);
            CheckEntry(target, directory: false);
            File.Delete(target);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
    }
}
