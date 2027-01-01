using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace EsWe.Service;

internal readonly record struct MountedStat(
    ulong Device, ulong Inode, long Size, Int128 ModifiedNs, Int128 ChangedNs, uint Links, ushort Mode, ulong MountId)
{
    internal bool IsDirectory => (Mode & 0xf000) == 0x4000;
    internal bool IsRegular => (Mode & 0xf000) == 0x8000;
    internal bool IsLink => (Mode & 0xf000) == 0xa000;
    internal bool Readable => (Mode & 0x124) != 0;
    internal bool Executable => (Mode & 0x49) != 0;
    internal string Identity => FormattableString.Invariant($"{Device}:{Inode}");
    internal string Revision => MountedFs.Hash(FormattableString.Invariant($"{Device}:{Inode}:{Size}:{ModifiedNs}:{ChangedNs}"));
}

internal static class MountedFs
{
    private const int CurrentDirectory = -100, NoFollow = 0x20000, CloseOnExec = 0x80000,
        DirectoryOnly = 0x10000, NonBlocking = 0x800, PathOnly = 0x200000;
    private static readonly StringComparer NameOrder = StringComparer.Create(CultureInfo.GetCultureInfo("en"), false);

    // Linux statx has a stable layout across architectures. FileInfo loses sub-tick
    // precision and does not expose ctime, which would invalidate existing saves.
    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public long Size;
        [FieldOffset(96)] public long ChangedSeconds;
        [FieldOffset(104)] public uint ChangedFraction;
        [FieldOffset(112)] public long ModifiedSeconds;
        [FieldOffset(120)] public uint ModifiedFraction;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
        [FieldOffset(144)] public ulong MountId;
    }

    [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
    private static extern int StatAt(int directory, string path, int flags, uint mask, out Statx info);

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenAt(int directory, string path, int flags);

    [DllImport("libc", EntryPoint = "faccessat", SetLastError = true)]
    private static extern int AccessAt(int directory, string path, int mode, int flags);

    [DllImport("libc", EntryPoint = "realpath", SetLastError = true)]
    private static extern IntPtr RealPath(string path, IntPtr result);

    [DllImport("libc", EntryPoint = "free")]
    private static extern void Free(IntPtr ptr);

    private static IOException Error(int error) => error == 2
        ? new FileNotFoundException("Mounted path does not exist")
        : new IOException($"Mounted path unavailable or unsafe: {Marshal.GetPInvokeErrorMessage(error)}");

    internal static string Canonical(string path, bool allowMissing = false)
    {
        var absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var ptr = RealPath(absolute, IntPtr.Zero);
        if (ptr == IntPtr.Zero)
        {
            var error = Marshal.GetLastPInvokeError();
            if (allowMissing && error == 2 && Path.GetDirectoryName(absolute) is { } parent)
                return Path.Join(Canonical(parent, true), Path.GetFileName(absolute));
            throw Error(error);
        }
        try
        {
            return Marshal.PtrToStringUTF8(ptr)!;
        }
        finally
        {
            Free(ptr);
        }
    }

    internal static bool Contains(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal);
    }

    internal static MountedStat Stat(string absolutePath) => ReadStat(CurrentDirectory, absolutePath, 0x100);
    internal static MountedStat Stat(FileStream stream) => Stat(stream.SafeFileHandle);

    internal static MountedStat Stat(SafeFileHandle handle)
    {
        var result = ReadStat(handle.DangerousGetHandle().ToInt32(), "", 0x1000);
        GC.KeepAlive(handle);
        return result;
    }

    private static MountedStat ReadStat(int directory, string name, int flags)
    {
        if (name.Contains('\0')) throw new IOException("Invalid mounted source path");
        // Request STATX_MNT_ID as well: bind mounts can share a device with application data.
        if (StatAt(directory, name, flags, 0x17ff, out var info) != 0)
            throw Error(Marshal.GetLastPInvokeError());
        if ((info.Mask & 0x3c7) != 0x3c7)
            throw new IOException("Mounted filesystem did not return file identity and revision");
        ulong major = info.Major, minor = info.Minor;
        var device = ((major & 0xfffff000) << 32) | ((major & 0xfff) << 8) |
                     ((minor & 0xffffff00) << 12) | (minor & 0xff);
        return new MountedStat(device, info.Inode, info.Size,
            (Int128)info.ModifiedSeconds * 1_000_000_000 + info.ModifiedFraction,
            (Int128)info.ChangedSeconds * 1_000_000_000 + info.ChangedFraction, info.Links, info.Mode,
            (info.Mask & 0x1000) != 0 ? info.MountId : device);
    }

    // Resolve each component relative to an already pinned directory. A path
    // replaced by a link or FIFO between enumeration and open must never be followed or block.
    private static SafeFileHandle Open(string path, bool directory)
    {
        if (!path.StartsWith('/') || path.Contains('\0'))
            throw new IOException("Invalid mounted source path");
        SafeFileHandle? parent = null;
        try
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i] is "." or "..") throw new IOException("Invalid mounted source path");
                var flags = i < parts.Length - 1 ? PathOnly | DirectoryOnly : directory ? DirectoryOnly : NonBlocking;
                var fd = OpenAt(parent?.DangerousGetHandle().ToInt32() ?? CurrentDirectory,
                    i == 0 ? "/" + parts[i] : parts[i], NoFollow | CloseOnExec | flags);
                if (fd < 0) throw Error(Marshal.GetLastPInvokeError());
                parent?.Dispose();
                parent = new SafeFileHandle(fd, ownsHandle: true);
            }
            if (parent == null) throw new IOException("Invalid mounted source path");
            var stat = Stat(parent);
            if (!stat.Readable || (directory ? !stat.IsDirectory || !stat.Executable : !stat.IsRegular))
                throw new IOException(directory ? "Unreadable mounted directory" : "Mounted source is not a readable regular file");
            if (directory && AccessAt(parent.DangerousGetHandle().ToInt32(), ".", 5, 0) != 0)
                throw Error(Marshal.GetLastPInvokeError());
            var result = parent;
            parent = null;
            return result;
        }
        finally
        {
            parent?.Dispose();
        }
    }

    internal static FileStream OpenRead(string absolutePath)
    {
        using var handle = Open(absolutePath, directory: false);
        // A FileStream constructed around a raw Linux descriptor can ignore
        // random-access offsets. Reopen the pinned inode, never the user path.
        return new FileStream($"/proc/self/fd/{handle.DangerousGetHandle().ToInt32()}", FileMode.Open,
            FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 64 * 1024);
    }

    internal static SafeFileHandle OpenDirectory(string absolutePath) => Open(absolutePath, directory: true);

    internal static void AssertDirectory(string absolutePath)
    {
        using var handle = OpenDirectory(absolutePath);
    }

    internal static (string Name, MountedStat Stat)[] ListDirectory(string absolutePath, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var handle = OpenDirectory(absolutePath);
        var before = Stat(handle);
        var directory = $"/proc/self/fd/{handle.DangerousGetHandle().ToInt32()}";
        var entries = Directory.EnumerateFileSystemEntries(directory)
            .Select(path =>
            {
                ct.ThrowIfCancellationRequested();
                return (Name: Path.GetFileName(path), Stat: Stat(path));
            })
            .OrderBy(entry => entry.Name, NameOrder)
            .ToArray();
        if (Stat(handle) != before)
            throw new IOException("Mounted directory changed during scan; retry the scan");
        return entries;
    }

    internal static void ValidateRelativePath(string relative)
    {
        if (string.IsNullOrEmpty(relative) || relative[0] == '/' || relative.Contains('\\') ||
            relative.Contains('\0') || Regex.IsMatch(relative, "^[a-zA-Z]:") ||
            relative.Split('/').Any(part => part is "" or "." or ".."))
            throw new IOException("Invalid mounted source path");
        var decoded = relative;
        for (var i = 0; i < 4 && Regex.IsMatch(decoded, "%(?:2[eEfF]|5[cC]|00|25)"); i++)
        {
            if (Regex.IsMatch(decoded, "%(?:2[fF]|5[cC]|00)|(?!%[a-fA-F0-9]{2})%"))
                throw new IOException("Invalid encoded mounted source path");
            decoded = Uri.UnescapeDataString(decoded);
            if (decoded.StartsWith('/') || decoded.Contains('\\') || decoded.Contains('\0') || decoded.Split('/').Contains(".."))
                throw new IOException("Invalid encoded mounted source path");
        }
    }

    internal static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    // JS JSON.stringify leaves non-ASCII paths (including surrogate pairs) unescaped.
    internal static string JsonString(string? text)
    {
        if (text == null) return "null";
        var json = new StringBuilder(text.Length + 2).Append('"');
        foreach (var character in text)
        {
            switch (character)
            {
                case '"': json.Append("\\\""); break;
                case '\\': json.Append("\\\\"); break;
                case '\n': json.Append("\\n"); break;
                case '\r': json.Append("\\r"); break;
                case '\b': json.Append("\\b"); break;
                case '\t': json.Append("\\t"); break;
                case '\f': json.Append("\\f"); break;
                case < ' ': json.Append($"\\u{(int)character:x4}"); break;
                default: json.Append(character); break;
            }
        }
        return json.Append('"').ToString();
    }
}
