namespace EsWe.Service;

internal sealed record MountedFile(string Path, string Revision, string? ContentType = null, byte[]? Content = null)
{
    internal MountedRoot? Root { get; init; }

    internal FileStream OpenRead()
    {
        try
        {
            Root?.AssertAvailable();
            var stream = MountedFs.OpenRead(Path);
            try
            {
                var stat = MountedFs.Stat(stream);
                Root?.CheckMount(stat);
                if (stat.Revision != Revision)
                    throw new ApiError(409, "Mounted file changed; rescan the mounted library before loading");
                return stream;
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new ApiError(503, "Mounted source unavailable or unsafe; rescan required");
        }
    }
}

internal sealed record MountedRoot(string Directory, string Identity)
{
    internal ulong? MountId { get; init; }

    internal void CheckMount(MountedStat stat)
    {
        if (MountId != null && stat.MountId != MountId)
            throw new IOException("Unexpected mount inside ES-DE overlay");
    }

    internal static MountedRoot Create(string path, IEnumerable<string> writable)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new InvalidOperationException("Mounted source directories must be configured as absolute existing paths");
        var directory = MountedFs.Canonical(path);
        MountedFs.AssertDirectory(directory);
        var info = MountedFs.Stat(directory);
        foreach (var target in writable)
        {
            if (MountedFs.Contains(directory, target) || MountedFs.Contains(target, directory) ||
                (System.IO.Directory.Exists(target) && info.Identity == MountedFs.Stat(target).Identity))
                throw new InvalidOperationException("Mounted source overlaps writable data/storage");
        }
        return new MountedRoot(directory, info.Identity);
    }

    internal void AssertAvailable()
    {
        var info = MountedFs.Stat(Directory);
        CheckMount(info);
        if (!info.IsDirectory || !info.Readable || !info.Executable || info.Identity != Identity)
            throw new IOException("Mounted source is unavailable or changed");
    }

    internal string PathFor(string relative)
    {
        MountedFs.ValidateRelativePath(relative);
        return Path.Join(Directory, relative);
    }

    internal FileStream Open(string relative)
    {
        AssertAvailable();
        var stream = MountedFs.OpenRead(PathFor(relative));
        try
        {
            if (MountId != null) CheckMount(MountedFs.Stat(stream));
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    internal MountedFile Verify(string relative, string revision)
    {
        var file = new MountedFile(PathFor(relative), revision) { Root = this };
        using var stream = file.OpenRead();
        return file;
    }

    internal IEnumerable<string> Walk(bool systemsOnly, CancellationToken ct, string relative = "")
    {
        AssertAvailable();
        var path = relative.Length == 0 ? Directory : PathFor(relative);
        var before = MountedFs.Stat(path);
        foreach (var (name, stat) in MountedFs.ListDirectory(path, ct))
        {
            ct.ThrowIfCancellationRequested();
            if (stat.IsLink || (relative.Length == 0 && systemsOnly &&
                (!stat.IsDirectory || MountedLibrary.ResolvePlatform(name) == null))) continue;
            var child = relative.Length == 0 ? name : $"{relative}/{name}";
            if (stat.IsDirectory)
            {
                foreach (var entry in Walk(systemsOnly, ct, child)) yield return entry;
            }
            else if (stat.IsRegular)
            {
                yield return child;
            }
        }
        if (MountedFs.Stat(path) != before)
            throw new IOException("Mounted directory changed during scan; retry the scan");
    }
}

internal sealed record MountedSources(MountedRoot Roms, MountedRoot? Bios)
{
    internal static MountedSources? From(EsWeOptions options)
    {
        if (!options.EnableSharedRomLibrary) return null;
        if (!OperatingSystem.IsLinux())
            throw new PlatformNotSupportedException("Mounted libraries require Linux filesystem identity and no-follow reads");
        if (options.SharedRomScanInterval is < 0 or > 86400)
            throw new InvalidOperationException("SharedRomScanInterval must be an integer from 0 to 86400 seconds");
        var data = options.DataDirectory;
        var storage = options.StorageDirectory.Length == 0 ? Path.Join(data, "storage") : options.StorageDirectory;
        var database = options.DatabasePath.Length == 0 ? data : Path.GetDirectoryName(Path.GetFullPath(options.DatabasePath))!;
        var writable = new[] { data, storage, database }.Select(path => MountedFs.Canonical(path, true)).Distinct().ToArray();
        var roms = MountedRoot.Create(options.SharedRomDirectory, writable);
        var bios = string.IsNullOrEmpty(options.SharedBiosDirectory)
            ? null : MountedRoot.Create(options.SharedBiosDirectory, writable);
        if (bios != null && (roms.Identity == bios.Identity || MountedFs.Contains(roms.Directory, bios.Directory) ||
            MountedFs.Contains(bios.Directory, roms.Directory)))
            throw new InvalidOperationException("Mounted ROM and BIOS directories must be disjoint");
        return new MountedSources(roms, bios);
    }
}
