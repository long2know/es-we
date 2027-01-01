using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal static partial class Api
{
    private static bool IsMountedBios(JsonObject bios) =>
        PreferenceText(bios["fileId"])?.StartsWith("mounted/", StringComparison.Ordinal) == true;

    private static void FilterPostedBioses(JsonObject emulator)
    {
        if (emulator["platform"] is not JsonObject platforms)
            return;
        foreach (var (name, settings) in platforms)
        {
            if (settings is not JsonObject platform)
                continue;
            if (PlatformRegistry.All.TryGetValue(name, out var definition) && definition.MountedOnly)
            {
                platform.Remove("bioses");
                continue;
            }
            if (platform["bioses"] is not JsonArray bioses)
                continue;
            for (var i = bioses.Count - 1; i >= 0; i--)
            {
                if (bioses[i] is not JsonObject bios || IsMountedBios(bios))
                    bioses.RemoveAt(i);
            }
        }
    }

    private static void MergeMountedBioses(HttpContext c, JsonObject preference)
    {
        if (preference["emulator"]!["platform"] is not JsonObject settings)
            return;
        var mounted = c.RequestServices.GetRequiredService<MountedLibrary>();
        // Split machines inherit compatible personal firmware from the original Amiga entry only.
        var amiga = (settings["amiga"] as JsonObject)?["bioses"] as JsonArray;
        foreach (var platform in PlatformRegistry.All.Values)
        {
            if (settings[platform.Name] is not JsonObject options)
                continue;
            var shared = mounted.Bioses(platform.Name);
            var merged = shared.DeepClone().AsArray();
            var personal = platform.AmigaVariant ? amiga : platform.MountedOnly ? null : options["bioses"] as JsonArray;
            if (personal is not null)
            {
                foreach (var bios in personal.OfType<JsonObject>())
                {
                    var name = PreferenceText(bios["fileName"]);
                    if (IsMountedBios(bios) || shared.Any(item => PreferenceText(item?["fileName"]) == name))
                        continue;
                    if (!platform.MountedOnly || platform.Bioses.Any(b => b.Name == name))
                        merged.Add(bios.DeepClone());
                }
            }
            options["bioses"] = merged;
        }
    }

    // Legacy IDs hash both 1 KiB slices even when they overlap, followed by the little-endian file size.
    private static async Task<string> FilePartialDigestAsync(IFormFile file, CancellationToken ct)
    {
        var size = (int)Math.Min(file.Length, 1024);
        var data = new byte[2 * size + sizeof(long)];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(data.AsMemory(0, size), ct);
        stream.Position = file.Length - size;
        await stream.ReadExactlyAsync(data.AsMemory(size, size), ct);
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(2 * size), file.Length);
        return Convert.ToHexStringLower(SHA256.HashData(data).AsSpan(0, 8));
    }

    private static JsonArray PersonalBioses(HttpContext c, string platform) =>
        (RequestPreference(c)["emulator"]?["platform"]?[platform]?["bioses"] as JsonArray)?.DeepClone().AsArray() ?? [];

    private static IResult SaveBioses(HttpContext c, string platform, JsonArray bioses)
    {
        var platforms = new JsonObject { [platform] = new JsonObject { ["bioses"] = bioses } };
        var emulator = new JsonObject { ["platform"] = platforms };
        return Results.Json(UpdatePreference(c, new JsonObject { ["emulator"] = emulator }));
    }

    private static async Task<IResult> AddBiosAsync(HttpContext c)
    {
        var input = await RomInput.FormAsync(c);
        var file = input.File();
        var platform = input.Platform(upload: true);
        if (file is null || platform is null)
            return input.Failure!;

        var name = file.FileName;
        if (name is "" or "." or ".." || name.IndexOfAny(['/', '\\', ':']) >= 0 || name.Any(char.IsControl))
            throw new ApiError(400, "Invalid BIOS file name");
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 ? name[dot..] : "";
        var digest = await FilePartialDigestAsync(file, c.RequestAborted);
        var fileId = $"bioses/{platform}/{digest}{extension}";
        var options = Options(c);
        if (!File.Exists(Storage.PathFor(options, fileId)))
        {
            await using var data = file.OpenReadStream();
            await Storage.PutAsync(options, fileId, data, c.RequestAborted);
        }

        var bioses = PersonalBioses(c, platform);
        var existing = bioses.OfType<JsonObject>().FirstOrDefault(bios => PreferenceText(bios["fileName"]) == name);
        if (existing is not null)
            existing["fileId"] = fileId;
        else
            bioses.Add(new JsonObject { ["fileId"] = fileId, ["fileName"] = name });
        return SaveBioses(c, platform, bioses);
    }

    private static IResult DeleteBios(HttpContext c)
    {
        var query = RomInput.Query(c);
        var name = query.Text("file_name", required: true);
        var platform = query.Platform(upload: true);
        if (name is null || platform is null)
            return query.Failure!;
        var bioses = PersonalBioses(c, platform);
        for (var i = bioses.Count - 1; i >= 0; i--)
        {
            if (bioses[i] is not JsonObject bios || PreferenceText(bios["fileName"]) != name)
                continue;
            if (IsMountedBios(bios))
                throw new ApiError(403, "Mounted BIOS files are read-only");
            // Content-addressed files may still be used by another user.
            bioses.RemoveAt(i);
        }
        return SaveBioses(c, platform, bioses);
    }
}
