using System.Globalization;
using System.Text.Json;
using Config = EsWe.Service.ScraperSettings.Config;

namespace EsWe.Service;

internal sealed partial class Scraper
{
    private async Task<JsonElement> ScreenLookupAsync(Config config, int platform, string? title,
        ScrapePayload? payload, CancellationToken ct)
    {
        var parameters = new Dictionary<string, string?>
        {
            ["devid"] = config.DevId,
            ["devpassword"] = config.DevPassword,
            ["softname"] = "ES-WE",
            ["output"] = "json",
            ["systemeid"] = platform.ToString(CultureInfo.InvariantCulture)
        };
        if (config.User.Length > 0)
        {
            parameters["ssid"] = config.User;
            parameters["sspassword"] = config.Password;
        }
        if (payload != null)
        {
            parameters["romtype"] = "rom";
            parameters["romnom"] = payload.Name;
            parameters["romtaille"] = payload.Size.ToString(CultureInfo.InvariantCulture);
            parameters["crc"] = payload.Crc;
        }
        else parameters["recherche"] = title;

        var endpoint = payload != null ? "jeuInfos.php" : "jeuRecherche.php";
        var root = await ProviderJsonAsync(config, ScreenRoot + endpoint, parameters, ct);
        if (root.ValueKind == JsonValueKind.Undefined) return default;
        var response = Field(root, "response");
        if (response.ValueKind != JsonValueKind.Object || Field(response, "erreur").ValueKind == JsonValueKind.String)
            throw ProviderFailure();
        return Field(response, payload != null ? "jeu" : "jeux");
    }

    private static int Preference(JsonElement item, Config config, bool language = false)
    {
        var code = Text(Field(item, language ? "langue" : "region"))?.ToLowerInvariant();
        if (code == (language ? config.Language : config.Region)) return 0;
        return language ? code == "en" ? 1 : 2 : code switch
        {
            "wor" => 1,
            "us" => 2,
            "eu" => 3,
            "jp" => 4,
            "ss" => 5,
            _ => 6
        };
    }

    private static Candidate? ScreenCandidate(JsonElement game, Config config, int platform, string title,
        ScrapePayload? payload)
    {
        if (Integer(Field(game, "id")) <= 0 || Integer(Field(Field(game, "systeme"), "id")) != platform ||
            Field(game, "notgame").ValueKind == JsonValueKind.True || Text(Field(game, "notgame")) is "true" or "1")
            return null;
        string? Localized(JsonElement items, bool language = false) =>
            Items(items).OrderBy(item => Preference(item, config, language)).Select(Text).FirstOrDefault(text => !string.IsNullOrEmpty(text));

        var names = Field(game, "noms");
        var name = SafeText(config, Localized(names) ?? Text(Field(game, "nom")));
        if (name == null || name.StartsWith("ZZZ(notgame):", StringComparison.OrdinalIgnoreCase)) return null;
        var genres = Items(Field(game, "genres")).Select(genre => Localized(Field(genre, "noms"), true))
            .OfType<string>().Distinct();
        var metadata = Metadata(config, name, Localized(Field(game, "synopsis"), true),
            Text(Field(game, "developpeur")), Text(Field(game, "editeur")), string.Join(", ", genres),
            Localized(Field(game, "dates")), Text(Field(game, "joueurs")));

        var media = new Dictionary<string, RemoteAsset>();
        foreach (var entry in Items(Field(game, "medias")).OrderBy(item => Preference(item, config)))
        {
            var kind = Text(Field(entry, "type"))?.ToLowerInvariant() switch
            {
                "box-2d" => "covers",
                "box-3d" => "3dboxes",
                "mixrbv1" or "mixrbv2" or "mix" => "miximages",
                "ss" => "screenshots",
                "video" or "video-normalized" => "videos",
                "manuel" => "manuals",
                "marquee" or "screenmarquee" or "wheel-hd" or "wheel" => "marquees",
                _ => null
            };
            if (kind == null || media.ContainsKey(kind) || Text(Field(entry, "url")) is not { Length: <= 8192 } link ||
                !Uri.TryCreate(link, UriKind.Absolute, out var url) || !AllowedMedia(url, "screenscraper", kind))
                continue;
            media[kind] = new(kind, url);
        }
        // jeuInfos also guesses by filename. Sending a hash isn't proof the provider matched it.
        var key = GameCatalog.Normalize(title);
        var confident = payload != null
            ? Items(Field(game, "roms")).Append(Field(game, "rom")).Any(rom =>
                string.Equals(Text(Field(rom, "romcrc")), payload.Crc, StringComparison.OrdinalIgnoreCase) &&
                (Text(Field(rom, "romsize")) == null || Integer(Field(rom, "romsize")) == payload.Size))
            : key != "" && Items(names).Select(Text).Append(name).OfType<string>().Any(alias => GameCatalog.Normalize(alias) == key);
        return new(metadata, media.Values.ToArray(), confident);
    }
}
