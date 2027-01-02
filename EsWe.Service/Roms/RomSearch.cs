using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dapper;

namespace EsWe.Service;

internal static partial class Api
{
    private static IResult SearchRoms(HttpContext c)
    {
        var input = RomInput.Query(c);
        var page = input.Number("page", 1);
        var size = input.Number("page_size", 100);
        var platform = input.Platform(upload: false);
        var query = input.Text("query", required: true);
        if (input.Failure is { } failure)
            return failure;

        var trimmed = Regex.Replace(query!, @"[\s\uFEFF]+", " ").Trim();
        var patterns = new List<string> { $"%{trimmed}%" };
        if (trimmed.Length > 1)
            patterns.Add($"%{string.Join('%', trimmed.EnumerateRunes())}%");
        var words = trimmed.Split(' ').Where(word => word.Length > 1).ToArray();
        if (words.Length > 1)
            patterns.AddRange(words.Select(word => $"%{word}%"));

        var args = new DynamicParameters();
        var from = BrowseRoms(c, args, platform, favorite: false);
        args.Add("Patterns", JsonSerializer.Serialize(patterns));
        using var db = Open(c);
        var candidates = db.Query($"""
            {SelectRom} {from}
            AND EXISTS (
                SELECT 1 FROM json_each(@Patterns) p
                WHERE r.file_name LIKE p.value OR r.game_name LIKE p.value
                    OR r.game_developer LIKE p.value OR r.game_publisher LIKE p.value
            )
            """, args);
        var ranking = new RomRanking(trimmed.ToLowerInvariant());
        var results = candidates.Cast<IDictionary<string, object?>>()
            .Select(row => (Row: row, Score: ranking.Score(row)))
            .Where(match => double.IsFinite(match.Score))
            .OrderBy(match => match.Score)
            .ToArray();

        // The search route accepts numeric parameters, including fractional and negative slice offsets.
        var offset = (page - 1) * size;
        int Boundary(double value)
        {
            var integer = Math.Truncate(value);
            return (int)Math.Clamp(integer < 0 ? results.Length + integer : integer, 0, results.Length);
        }
        var start = Boundary(offset);
        var end = Boundary(offset + size);
        var roms = new JsonArray(results.Skip(start).Take(end - start).Select(item => Wire(item.Row)).ToArray());
        var data = new JsonObject
        {
            ["pagination"] = RomPagination(page, size, results.Length),
            ["query"] = query,
            ["roms"] = WithResumeHints(c, db, roms),
            ["trimmedQuery"] = trimmed
        };
        if (platform is not null)
            data["platform"] = platform;
        return Results.Json(data);
    }

    private sealed class RomRanking(string query)
    {
        private const int Width = 32;
        private const int MaxOffset = 90;
        private static readonly (string Field, double Weight)[] Keys =
        [
            ("game_name", 0.4), ("file_name", 0.3), ("game_developer", 0.2),
            ("game_publisher", 0.2), ("platform", 0.2)
        ];

        private sealed record Chunk(int Offset, int Length, Dictionary<char, uint> Masks);
        private readonly Chunk[] chunks = Split(query).ToArray();

        // Each bit represents a suffix of a 32-character query window. The final window overlaps.
        private static IEnumerable<Chunk> Split(string pattern)
        {
            var length = Math.Min(Width, pattern.Length);
            for (var index = 0; index < pattern.Length; index += Width)
            {
                var start = Math.Min(index, pattern.Length - length);
                var masks = new Dictionary<char, uint>();
                for (var bit = 0; bit < length; bit++)
                {
                    var ch = pattern[start + length - bit - 1];
                    masks[ch] = masks.GetValueOrDefault(ch) | (1u << bit);
                }
                yield return new Chunk(start, length, masks);
            }
        }

        internal double Score(IDictionary<string, object?> row)
        {
            if (query.Length == 0)
                return 0;
            var combined = 1d;
            var matched = false;
            foreach (var (field, weight) in Keys)
            {
                if (row[field] is not string value || string.IsNullOrWhiteSpace(value))
                    continue;
                var score = FieldScore(value.ToLowerInvariant());
                if (!double.IsFinite(score))
                    continue;
                matched = true;
                var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                var norm = Math.Round(1 / Math.Sqrt(words), 3, MidpointRounding.AwayFromZero);
                combined *= Math.Pow(score == 0 ? double.BitIncrement(1) - 1 : score, norm * (weight / 1.3));
            }
            return matched ? combined : double.PositiveInfinity;
        }

        private double FieldScore(string text)
        {
            if (text == query)
                return 0;
            var total = 0d;
            var matched = false;
            foreach (var chunk in chunks)
            {
                var (hit, score) = Match(text, chunk);
                matched |= hit;
                total += score;
            }
            return matched ? total / chunks.Length : double.PositiveInfinity;
        }

        // Bounded Bitap: edits cost 1/length, distance costs 1/100. Narrow the next edit
        // pass to positions that could improve on the last accepted match.
        private static (bool Hit, double Score) Match(string text, Chunk chunk)
        {
            var target = Math.Min(text.Length, chunk.Offset);
            var origin = Math.Max(0, target - MaxOffset - 1);
            var complete = 1u << (chunk.Length - 1);
            Span<uint> suffixes = stackalloc uint[2 * MaxOffset + Width + 2];
            suffixes.Clear();
            var radius = MaxOffset;
            var cutoff = 0.9;
            var score = 1d;
            var hit = false;
            for (var edits = 0; edits < chunk.Length; edits++)
            {
                var penalty = edits / (double)chunk.Length;
                if (penalty > cutoff)
                    break;
                while (penalty + radius / 100d > cutoff)
                    radius--;
                var left = Math.Max(0, target - radius);
                var right = Math.Min(text.Length, target + radius) + chunk.Length - 1;
                var current = (1u << edits) - 1;
                var diagonal = suffixes[right - origin + 1];
                for (var pos = right; pos >= left; pos--)
                {
                    var previous = suffixes[pos - origin];
                    var mask = pos < text.Length ? chunk.Masks.GetValueOrDefault(text[pos]) : 0;
                    current = ((current << 1) | 1) & mask;
                    if (edits > 0)
                        current |= ((previous | diagonal) << 1) | diagonal | 1;
                    diagonal = previous;
                    suffixes[pos - origin] = current;
                    if ((current & complete) == 0)
                        continue;
                    score = penalty + Math.Abs(pos - target) / 100d;
                    if (score > cutoff)
                        continue;
                    hit = true;
                    cutoff = score;
                    if (pos <= target)
                        break;
                    left = Math.Max(0, 2 * target - pos - 1);
                }
            }
            return (hit, Math.Max(0.001, score));
        }
    }
}
