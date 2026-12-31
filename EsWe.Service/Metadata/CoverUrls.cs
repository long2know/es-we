using System.Text.RegularExpressions;

namespace EsWe.Service;

internal static class CoverUrls
{
    private static readonly IReadOnlyDictionary<string, string> Pins = new Dictionary<string, string>
    {
        ["Atari_-_2600"] = "13f3b4c2393c79f8f03850609067fe9db5da40a1",
        ["Atari_-_5200"] = "30b60c8a3bf2eff5c977ca09e909b9ef06a8c5c0",
        ["Atari_-_7800"] = "c8190373b1d1c1fb7a82c351fbca880fab9d1993",
        ["Atari_-_Lynx"] = "1f80ecfa4bf824af5be14af736e61c8f41fd21f5",
        ["Bandai_-_WonderSwan"] = "aa3cfe8a087b33ae0864f22745f3f49827a3583e",
        ["Bandai_-_WonderSwan_Color"] = "4937a9a5c69a9fde504fe6593916ab606784af9c",
        ["Coleco_-_ColecoVision"] = "17a09fab3eef20022e5f19022c7aa4dab5cef163",
        ["Commodore_-_Amiga"] = "5d3d2d0788344c5606a28bc99210424d9278fcdc",
        ["Commodore_-_CD32"] = "f74ad0dc36be5883f60573fad3bd6254dc1241df",
        ["Commodore_-_CDTV"] = "d9ef58d295559207d762c9bea34a33da45a66e29",
        ["Fairchild_-_Channel_F"] = "f4463eafc549fe8dd371becc107a153f9d5e9b53",
        ["Handheld_Electronic_Game"] = "a717495b41498c469ff4579797a6bf4e76fb766a",
        ["Magnavox_-_Odyssey2"] = "63e9a9e0359c0bc24174b9eaba03e590bae3ab58",
        ["MAME"] = "209fb75fc1cf2ed4ba6f398d18cfb0faab4ae935",
        ["NEC_-_PC_Engine_-_TurboGrafx_16"] = "488bcadd66ba83c473ba55f29ce1e0f6b3bf823e",
        ["Nintendo_-_Family_Computer_Disk_System"] = "09337470d081504faee7b0b6bcee0bdf8182c292",
        ["Nintendo_-_Game_Boy"] = "d963e89e95c1fe48df9fdb88ccb60f7d1ffc68d3",
        ["Nintendo_-_Game_Boy_Advance"] = "1d180fd504e63eff98cb94653eff2ddcd5d03647",
        ["Nintendo_-_Game_Boy_Color"] = "2c54e12ed7d9acd3124497bf5a9b107ab69d0d41",
        ["Nintendo_-_Nintendo_64"] = "ff0badea277f2d2d15e9008b04f1a0fd6abc40a3",
        ["Nintendo_-_Nintendo_Entertainment_System"] = "8cc31d11631684ea26e5e2c0d4d77d5f30651a1d",
        ["Nintendo_-_Super_Nintendo_Entertainment_System"] = "8ab381469ab76eb65d6db494fc6195a84c3ef4de",
        ["Nintendo_-_Virtual_Boy"] = "75693093d5c9bce8fc61ec073877384c47c82cb6",
        ["Philips_-_Videopac"] = "2a43c1d80347b2f2d8122e49adb8f7366eb15551",
        ["Sega_-_32X"] = "eea9df070a32a4fb0765353327aba3c4608e7066",
        ["Sega_-_Game_Gear"] = "3064122416ceab894340f35caf1f641713abb51d",
        ["Sega_-_Master_System_-_Mark_III"] = "7561221e20c398326268b5aa9dbe48ba967cf45c",
        ["Sega_-_Mega_Drive_-_Genesis"] = "fa297306ef552f00b0a5b0f2569a8df883d7aea6",
        ["Sega_-_SG-1000"] = "3a0e96504581c36cbb8a0d6860099565142ef7fd",
        ["SNK_-_Neo_Geo_Pocket"] = "3932af2130b55ae1d666632c79fc99515ed5438c",
        ["SNK_-_Neo_Geo_Pocket_Color"] = "2b397b7b0a7e0056cfe787599578ddf8724f1859",
        ["Sony_-_PlayStation"] = "ccee75c7744d81676b6725307aca27ef6be6231a"
    };

    private static string Filename(string title) => Regex.Replace(title, @"[&*/:`<>?\\|""]", "_") + ".png";

    // The original artworkTarget is a hash of the encodeURIComponent URL, not the RFC3986 mirror URL.
    private static string Component(string value) => Uri.EscapeDataString(value).Replace("%21", "!").Replace("%27", "'")
        .Replace("%28", "(").Replace("%29", ")").Replace("%2A", "*");

    internal static string Thumbnail(string system, string title) =>
        $"https://thumbnails.libretro.com/{Component(system)}/Named_Boxarts/{Component(Filename(title))}";

    internal static string? Mirror(string system, string title)
    {
        var repository = system.Replace(' ', '_').TrimEnd('+');
        return Pins.TryGetValue(repository, out var version)
            ? $"https://cdn.jsdelivr.net/gh/libretro-thumbnails/{repository}@{version}/Named_Boxarts/{Uri.EscapeDataString(Filename(title))}"
            : null;
    }
}
