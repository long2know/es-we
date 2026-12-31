using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    internal static string FileId(string kind, string relative)
    {
        MountedFs.ValidateRelativePath(relative);
        return $"mounted/{kind}/{MountedFs.Hash(relative)}";
    }

    internal static string? ResolvePlatform(string directory)
    {
        var name = directory.ToLowerInvariant();
        return name switch
        {
            "amiga500" or "amigawhdload" or "commodore amiga" or "whdload" => "amiga",
            "coleco" => "colecovision",
            "famicom" => "nes",
            "fbneo" or "mame" or "mame2003" or "mame2003-plus" or "neogeo" => "arcade",
            "gameboy" => "gb",
            "gameboyadvance" => "gba",
            "gameboycolor" => "gbc",
            "lynx" => "atarilynx",
            "mastersystem" => "sms",
            "md" or "megadrive" => "genesis",
            "pcenginecd" or "supergrafx" or "tg16" => "pcengine",
            "ps1" => "psx",
            "sfc" => "snes",
            "sg1000" => "sg-1000",
            "virtualboy" => "vb",
            "ws" => "wonderswan",
            "wsc" => "wonderswancolor",
            _ => PlatformRegistry.All.ContainsKey(name) ? name : null
        };
    }

    private static readonly HashSet<string> KnownRomExtensions = PlatformRegistry.All.Values
        .SelectMany(platform => platform.FileExtensions)
        .Concat([".7z", ".rar", ".img", ".rom", ".smd", ".v64"])
        .ToHashSet(StringComparer.Ordinal);

    private static bool HasAmigaPlaylists(string platform) =>
        platform is "amiga" or "amiga600" or "amiga1200" or "amigacd32";

    private static bool IsFloppyExtension(string ext) => ext is ".adf" or ".adz" or ".dms";

    private static bool IsAmigaArchiveMedia(string ext) => ext is
        ".adf" or ".adz" or ".dms" or ".hdf" or ".hdz" or ".iso" or ".chd" or ".ipf" or ".fdi" or ".scp" or
        ".ima" or ".img" or ".raw" or ".cue" or ".bin" or ".ccd" or ".mds" or ".mdf" or ".nrg" or ".uae" or
        ".m3u" or ".m3u8" or ".lha" or ".lzh" or ".7z" or ".rar" or ".zip";

    private static string Extension(string path)
    {
        var dot = path.LastIndexOf('.');
        return dot > path.LastIndexOf('/') + 1 ? path[dot..] : "";
    }

    internal static bool IsRecognized(string platform, string extension) => GetFormat(platform, extension, out _);

    private static bool GetFormat(string platform, string extension, out string? reason)
    {
        reason = null;
        if (!PlatformRegistry.All.TryGetValue(platform, out var definition)) return false;
        var ext = extension.ToLowerInvariant();
        if (definition.FileExtensions.Contains(ext)) return true;
        var amiga = HasAmigaPlaylists(platform);
        if (platform == "cdtv" && (IsAmigaArchiveMedia(ext) || KnownRomExtensions.Contains(ext)))
            reason = "CDTV accepts only standalone CHD or ISO images. No source conversion is performed.";
        else if (amiga && ext == ".ipf")
            reason = "IPF disks require CAPSIMG, which is not available in the browser version of PUAE.";
        else if ((amiga && (IsFloppyExtension(ext) || ext is ".hdf" or ".hdz" or ".m3u")) ||
                 (platform == "psx" && ext is ".pbp" or ".m3u"))
            return true;
        else if (ext is ".cue" or ".m3u" or ".m3u8" or ".iso" or ".ccd" or ".gdi" or ".pbp")
            reason = amiga || platform == "cdtv"
                ? "Use a floppy M3U playlist or a standalone CHD or ISO under amigacd32 or cdtv. No source conversion is performed."
                : "This mounted disc/playlist format is not supported. PlayStation mounts accept standalone CHD, compatible single-disc PBP, or M3U listing only CHDs. No source conversion is performed.";
        else if (KnownRomExtensions.Contains(ext))
            reason = $"The {extension} format is not supported for {platform} by this browser integration. The source is indexed without conversion and cannot be launched.";
        return reason != null;
    }

    private static string? AmigaForeverAlias(string name) => name switch
    {
        "kick33180.A500" => "amiga-os-120.rom",
        "kick34005.A500" => "amiga-os-130.rom",
        "kick37175.A500" => "amiga-os-204.rom",
        "kick37350.A600" => "amiga-os-205-a600.rom",
        "kick40063.A600" => "amiga-os-310-a600.rom",
        "kick39106.A1200" => "amiga-os-300-a1200.rom",
        "kick40068.A1200" => "amiga-os-310-a1200.rom",
        "kick40068.A4000" => "amiga-os-310-a4000.rom",
        "kick40060.CD32" => "amiga-os-310-cd32.rom",
        "kick40060.CD32.ext" => "amiga-os-310-cd32-ext.rom",
        "kick34005.CDTV" => "amiga-os-130-cdtv-ext.rom",
        _ => null
    };

    private sealed record BiosRequirement(string Name, string? Md5, HashSet<string> Platforms);

    private sealed class BiosIndex
    {
        internal Dictionary<string, MountedFile> Files { get; } = [];
        internal Dictionary<string, Dictionary<string, string>> Platforms { get; } = [];
    }

    private static Dictionary<string, List<BiosRequirement>> BiosRequirements()
    {
        var names = new Dictionary<string, List<BiosRequirement>>(StringComparer.OrdinalIgnoreCase);
        foreach (var platform in PlatformRegistry.All.Values)
        {
            foreach (var bios in platform.Bioses)
            {
                Add(bios.Name);
                if (bios.Md5 != null && AmigaForeverAlias(bios.Name) is { } alias) Add(alias);

                void Add(string filename)
                {
                    if (!names.TryGetValue(filename, out var requirements))
                        names.Add(filename, requirements = []);
                    var match = requirements.FirstOrDefault(item => item.Name == bios.Name && item.Md5 == bios.Md5);
                    if (match == null)
                        requirements.Add(match = new BiosRequirement(bios.Name, bios.Md5, []));
                    match.Platforms.Add(platform.Name);
                    if (ResolvePlatform(platform.Name) is { } canonical) match.Platforms.Add(canonical);
                }
            }
        }
        return names;
    }

    private static BiosIndex DiscoverBios(MountedRoot? root, List<string> warnings, CancellationToken ct)
    {
        var index = new BiosIndex();
        if (root == null) return index;
        var requirements = BiosRequirements();
        var buffer = new byte[64 * 1024];
        foreach (var relative in root.Walk(false, ct))
        {
            if (!requirements.TryGetValue(Path.GetFileName(relative), out var matches)) continue;
            using var stream = root.Open(relative);
            var stat = MountedFs.Stat(stream);
            if (stat.Size is 0 or > 32 * 1024 * 1024)
            {
                warnings.Add($"BIOS {relative}: empty or larger than the 32 MiB discovery limit");
                continue;
            }
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            for (var remaining = stat.Size; remaining > 0; remaining -= buffer.Length)
            {
                ct.ThrowIfCancellationRequested();
                var count = (int)Math.Min(remaining, buffer.Length);
                stream.ReadExactly(buffer, 0, count);
                hash.AppendData(buffer, 0, count);
            }
            if (MountedFs.Stat(stream) != stat)
                throw new IOException("Mounted BIOS changed during scan; retry the scan");
            var md5 = Convert.ToHexStringLower(hash.GetHashAndReset());
            var fileId = FileId("bios", relative);
            foreach (var requirement in matches)
            {
                if (requirement.Md5 != null && requirement.Md5 != md5)
                {
                    warnings.Add($"BIOS {relative}: checksum does not match {requirement.Name}; not selected");
                    continue;
                }
                foreach (var platform in requirement.Platforms)
                {
                    if (!index.Platforms.TryGetValue(platform, out var files))
                        index.Platforms.Add(platform, files = []);
                    if (files.TryAdd(requirement.Name, fileId))
                        index.Files[fileId] = new MountedFile(root.PathFor(relative), stat.Revision) { Root = root };
                }
            }
        }
        return index;
    }

    internal JsonArray Bioses(string platform)
    {
        var result = new JsonArray();
        if (_snapshot.Bios.Platforms.TryGetValue(platform, out var files))
        {
            foreach (var (name, id) in files)
                result.Add(new JsonObject { ["fileId"] = id, ["fileName"] = name, ["mounted"] = true });
        }
        return result;
    }
}
