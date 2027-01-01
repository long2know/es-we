using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal sealed record BiosDefinition(string Name, string? Md5 = null, bool Required = false);

internal sealed record PlatformDefinition(
    string Name, string[] FileExtensions, string LibretroName, BiosDefinition[] Bioses,
    string[] Cores, bool MountedOnly)
{
    internal bool AmigaVariant => Name is "amiga600" or "amiga1200" or "amigacd32" or "cdtv";
    internal bool OptInMount => MountedOnly && !AmigaVariant;
}

internal static class PlatformRegistry
{
    // Snapshots of platforms (in settings order), Object.keys(cores) and defaultPreference.
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal static IReadOnlyDictionary<string, PlatformDefinition> All { get; } =
        Read<Dictionary<string, PlatformDefinition>>("platforms");
    internal static IReadOnlySet<string> CoreNames { get; } = Read<HashSet<string>>("cores");
    private static readonly JsonObject Defaults = Read<JsonObject>("defaults");

    internal static JsonObject DefaultPreference() => Defaults.DeepClone().AsObject();

    private static T Read<T>(string name) where T : class
    {
        using var resource = typeof(PlatformRegistry).Assembly.GetManifestResourceStream(
            typeof(PlatformRegistry), $"Preferences.{name}.json")
            ?? throw new InvalidOperationException($"Missing Preferences/{name}.json.");
        return JsonSerializer.Deserialize<T>(resource, JsonOptions)
            ?? throw new InvalidDataException($"Invalid Preferences/{name}.json.");
    }
}

internal static partial class Api
{
    internal static bool KnownPlatform(string platform) => PlatformRegistry.All.ContainsKey(platform);

    internal static bool UploadPlatform(string platform) =>
        PlatformRegistry.All.TryGetValue(platform, out var definition) && !definition.MountedOnly;

    internal static string[] Cores(string platform) =>
        PlatformRegistry.All.TryGetValue(platform, out var definition) ? definition.Cores : [];
}
