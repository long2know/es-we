using System.Text.Json;
using System.Text.Json.Nodes;

namespace EsWe.Service;

internal sealed partial class MountedLibrary
{
    private static string[] ManualFields(JsonObject source)
    {
        if (source["manualMetadataFields"] is JsonArray fields)
            return fields.Select(field => field!.GetValue<string>()).Distinct().ToArray();
        return source["metadata"]?.GetValue<string>() == "manual"
            ? ["gameDescription", "gameDeveloper", "gameGenres", "gameName", "gamePlayers", "gamePublisher", "gameReleaseDate"]
            : [];
    }

    private static void ApplyCatalogDetails(RomRow rom, CatalogDetails details, string[] manual)
    {
        if (!manual.Contains("gameDescription")) rom.GameDescription = null;
        if (!manual.Contains("gameDeveloper")) rom.GameDeveloper = details.Developer;
        if (!manual.Contains("gameGenres")) rom.GameGenres = details.Genres;
        if (!manual.Contains("gamePlayers")) rom.GamePlayers = details.Players;
        if (!manual.Contains("gamePublisher")) rom.GamePublisher = details.Publisher;
        if (!manual.Contains("gameReleaseDate")) rom.GameReleaseDate = null;
        rom.GameReleaseYear = manual.Contains("gameReleaseDate") ? null : details.Year;
        rom.GameRating = null;
        rom.LaunchboxGameId = null;
        rom.LibretroGameId = null;
        rom.RawGameMetadata = null;
    }

    private static JsonObject Selection(string name, string? id, string? shortName, string[]? covers)
    {
        var selection = new JsonObject { ["name"] = name };
        if (id != null) selection["id"] = id;
        if (shortName != null) selection["shortName"] = shortName;
        if (covers != null) selection["coverNames"] = JsonSerializer.SerializeToNode(covers);
        return selection;
    }

    private static void RecordMatch(JsonObject source, bool manual, bool found = true)
    {
        source["metadata"] = manual ? "manual" : "ready";
        source["metadataAttemptedAt"] = Api.Now();
        source["metadataOutcome"] = found ? "matched" : "no-match";
        source.Remove("metadataError");
    }

    internal async Task<RomRow> IdentifyRomAsync(RomRow rom, IdentificationRequest request, CancellationToken ct)
    {
        CheckMetadataPolicy(repair: false);
        var source = MetadataSource(rom);
        var platform = CatalogPlatform(rom, source);
        if (platform is "amigacd32" or "cdtv")
            throw new ApiError(422, $"Use Find match to select a title from the {(platform == "cdtv" ? "CDTV" : "CD32")} catalog");
        if (source["playlist"]?["inferred"]?.GetValue<bool>() == true)
            CheckMetadataSource(rom, source);
        return await EnrichRomAsync(rom, source, null, request, ct);
    }

    private async Task<RomRow> EnrichRomAsync(RomRow rom, JsonObject source, MetadataJob? job,
        IdentificationRequest? request, CancellationToken ct)
    {
        CheckMetadataPolicy();
        var manual = request != null;
        if (!manual && source["metadata"]?.GetValue<string>() == "manual")
            return rom;
        CheckLegacyCatalog(rom, source);
        RequireIdentificationProvider(rom.Platform);
        var amiga = AmigaSystem(rom.Platform) && !manual;
        try
        {
            var identification = await IdentifyContentAsync(rom, source, ct);
            if (!ReferenceEquals(source["identification"], identification))
            {
                // Commit the digest independently of provider availability, even for unsuccessful attempts.
                source["identification"] = identification;
                rom = SaveMetadata(rom, source);
            }
            if (!manual && identification["mode"]?.GetValue<string>() == "ambiguous")
                throw new MetadataFailure(identification["error"]?.GetValue<string>() ??
                    "Ambiguous ZIP requires an explicit manual metadata match");

            if (amiga)
            {
                var catalog = await AmigaCatalogAsync(CatalogPlatform(rom, source), job, ct);
                var match = catalog.Match(identification, source["playlist"] as JsonObject);
                source["amigaCatalogVersion"] = 1;
                if (match != null)
                {
                    var names = source["artworkMatch"] != null ? CurrentCoverNames(rom, source) : match.CoverNames;
                    var art = await ResolveArtworkAsync(rom, source, names, ct,
                        retry: job?.RetryArtwork == true || source["catalogMatch"] == null, automatic: job?.Automatic == true);
                    CheckMetadataSource(rom, source);
                    ApplyCatalogDetails(rom, match.Details, []);
                    art.Apply(rom, source);
                    rom.GameName = match.Title;
                    source["catalogMatch"] = Selection(match.Name, match.Id, null, match.CoverNames);
                    identification["confidence"] = match.Confidence;
                }
                else
                    CheckMetadataSource(rom, source);
                RecordMatch(source, manual: false, found: match != null);
                return SaveMetadata(rom, source);
            }

            var metadata = await FindProviderMatchAsync(rom.Platform, identification, request, ct);
            var covers = !manual && source["artworkMatch"] != null
                ? CurrentCoverNames(rom, source) : ProviderCoverNames(metadata, metadata.Name);
            var artwork = await ResolveArtworkAsync(rom, source, covers, ct,
                retry: manual || job?.RetryArtwork == true, automatic: job?.Automatic == true);
            metadata.Apply(rom);
            artwork.Apply(rom, source);
            if (manual)
            {
                source.Remove("artworkMatch");
                source["manualMetadataFields"] = new JsonArray();
            }
            else source.Remove("manualMetadataFields");
            source.Remove("catalogMatch");
            var expected = identification["md5"]?.GetValue<string>();
            var actual = ProviderString(metadata.Libretro, "md5");
            identification["confidence"] = !manual && !string.IsNullOrEmpty(expected) &&
                string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase) ? "content" : "filename";
            RecordMatch(source, manual);
            return SaveMetadata(rom, source);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is
            MetadataFailure or InvalidDataException or HttpRequestException or IOException or UnauthorizedAccessException
            or OperationCanceledException or ApiError { Code: "catalog-provider" })
        {
            var message = MetadataErrorMessage(error);
            if (amiga) source["amigaCatalogVersion"] = 1;
            if (source["metadata"]?.GetValue<string>() != "manual") source["metadata"] = "error";
            source["metadataAttemptedAt"] = Api.Now();
            source["metadataError"] = message;
            source["metadataOutcome"] = error is MetadataFailure { NoMatch: true } ? "no-match" : "error";
            SaveMetadata(rom, source);
            if (error is ApiError) throw;
            throw new ApiError(502, message);
        }
    }

    private static bool EditionDetail(string name, JsonNode? prior, string? candidate)
    {
        if (prior == null) return candidate == null;
        if (prior is not JsonValue field || !field.TryGetValue<string>(out var detail)) return false;
        return candidate != null ? detail == candidate :
            name.Contains($"({detail})", StringComparison.Ordinal) || name.Contains($"[{detail}]", StringComparison.Ordinal);
    }

    private static bool SameRelease(RomRow rom, JsonObject source, CatalogEntry entry)
    {
        if (source["catalogMatch"] is JsonObject confirmed)
            return confirmed["id"]?.GetValue<string>() == entry.Id;
        if (rom.RawGameMetadata == null) return false;
        var previous = (JsonNode.Parse(rom.RawGameMetadata) as JsonObject)?["libretro"] as JsonObject;
        return previous != null && ValidProviderSection(previous, true) &&
            ProviderString(previous, "name") == entry.Name &&
            ProviderString(previous, "platform") == PlatformRegistry.All[CatalogPlatform(rom, source)].LibretroName &&
            (string.IsNullOrEmpty(rom.LibretroGameId) || ProviderString(previous, "id") == rom.LibretroGameId) &&
            EditionDetail(entry.Name, previous["region"], entry.Region) &&
            EditionDetail(entry.Name, previous["revision"], entry.Revision) &&
            (string.IsNullOrEmpty(entry.ShortName) ||
                Path.GetFileNameWithoutExtension(ProviderString(previous, "romName")) == entry.ShortName);
    }

    internal async Task<string> ApplyMatchAsync(RomRow rom, string candidateId, string snapshot, bool coverOnly,
        CancellationToken ct)
    {
        var source = MetadataSource(rom);
        var platform = CheckCatalogSource(rom, source);
        if (snapshot != MatchSnapshot(rom))
            throw MetadataStale();
        var entry = (await CatalogAsync(platform).WaitAsync(ct)).Select(candidateId);
        var sameRelease = !coverOnly && SameRelease(rom, source, entry);
        var names = sameRelease && source["artworkMatch"] != null ? CurrentCoverNames(rom, source) : entry.CoverNames;
        var artwork = await ResolveArtworkAsync(rom, source, names, ct, retry: true, refresh: coverOnly);
        CheckMetadataSource(rom, source);
        var selection = Selection(entry.Name, coverOnly ? null : entry.Id, entry.ShortName,
            AmigaSystem(rom.Platform) ? entry.CoverNames : null);
        if (coverOnly)
        {
            if (artwork.State != "ready" || artwork.FileIds == null)
                return artwork.Outcome;
            source["artworkMatch"] = selection;
        }
        else
        {
            var manual = ManualFields(source);
            if (!sameRelease)
            {
                ApplyCatalogDetails(rom, entry.Details, manual);
                source.Remove("artworkMatch");
                (source["identification"] as JsonObject)?.Remove("confidence");
            }
            rom.GameName = entry.Name;
            source["catalogMatch"] = selection;
            source["manualMetadataFields"] = JsonSerializer.SerializeToNode(manual.Where(field => field != "gameName"));
            RecordMatch(source, manual: true);
        }
        artwork.Apply(rom, source);
        SaveMetadata(rom, source);
        return artwork.Outcome;
    }
}
