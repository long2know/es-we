using System.Text.Json;
using System.Text.RegularExpressions;

namespace EsWe.Service;

internal static partial class Api
{
    private sealed class ActivityInput(HttpContext c)
    {
        private readonly List<object> issues = [];
        internal IResult? Error => issues.Count == 0 ? null : InvalidFields(issues);

        private string InvalidType(string? field, string received)
        {
            var expected = field is null ? "object" : "string";
            issues.Add(new
            {
                expected,
                code = "invalid_type",
                path = field is null ? Array.Empty<string>() : [field],
                message = $"Invalid input: expected {expected}, received {received}"
            });
            return "";
        }

        private static string JsonType(JsonElement element) => element.ValueKind switch
        {
            JsonValueKind.False or JsonValueKind.True => "boolean",
            _ => element.ValueKind.ToString().ToLowerInvariant()
        };

        internal async ValueTask<string> JsonString(string field)
        {
            if (!c.Request.HasJsonContentType())
                return InvalidType(field, "undefined");
            var json = await c.Request.ReadFromJsonAsync<JsonElement>(c.RequestAborted);
            if (json.ValueKind != JsonValueKind.Object)
                return InvalidType(null, JsonType(json));
            if (!json.TryGetProperty(field, out var property) || property.ValueKind != JsonValueKind.String)
                return InvalidType(field, JsonType(property));

            var value = property.GetString()!;
            if (field == "name")
                value = TrimName(value);
            var path = new[] { field };
            if (value.Length == 0)
                issues.Add(new
                {
                    origin = "string",
                    code = "too_small",
                    minimum = 1,
                    inclusive = true,
                    path,
                    message = "Too small: expected string to have >=1 characters"
                });
            if (field != "name")
                return value;

            if (value.Length > 60)
                issues.Add(new
                {
                    origin = "string",
                    code = "too_big",
                    maximum = 60,
                    inclusive = true,
                    path,
                    message = "Too big: expected string to have <=60 characters"
                });
            if (value.Length == 0 || value.Any(char.IsControl))
                issues.Add(new
                {
                    origin = "string",
                    code = "invalid_format",
                    format = "regex",
                    pattern = @"/^\P{Cc}+$/u",
                    path,
                    message = @"Invalid string: must match pattern /^\P{Cc}+$/u"
                });
            return value;
        }

        private static string TrimName(string name)
        {
            // ECMAScript trim includes BOM but not the NEL control character.
            static bool Space(char ch) => ch == '\uFEFF' || ch != '\u0085' && char.IsWhiteSpace(ch);
            var start = 0;
            var end = name.Length;
            while (start < end && Space(name[start]))
                start++;
            while (start < end && Space(name[end - 1]))
                end--;
            return name[start..end];
        }

        internal static string NameKey(string name)
        {
            // JavaScript full lowercase expands dotted I and uses word-final sigma, unlike simple invariant casing.
            if (name.Contains('Σ'))
            {
                const string cased = @"[\p{Lu}\p{Ll}\p{Lt}]";
                const string skip = @"[\p{Mn}\p{Me}\p{Cf}\p{Lm}\p{Sk}'.:··՟״‘’․‧︓﹒﹕＇．：]*";
                name = Regex.Replace(name, $"(?<={cased}{skip})Σ(?!{skip}{cased})", "ς");
            }
            return name.Replace("İ", "i\u0307").ToLowerInvariant().Normalize();
        }

        internal async ValueTask<(string Core, string Rom)> LaunchForm()
        {
            IFormCollection? form;
            try
            {
                form = c.Request.HasFormContentType ? await c.Request.ReadFormAsync(c.RequestAborted) : null;
            }
            catch (InvalidDataException)
            {
                throw new ApiError(400, "Malformed FormData request. Failed to parse body as FormData.");
            }

            string Read(string field)
            {
                var values = form?.Keys.Contains(field, StringComparer.Ordinal) == true ? form[field] : default;
                var count = values.Count + (form?.Files.Count(file => file.Name == field) ?? 0);
                if (count == 1 && values.Count == 1)
                    return values[0]!;
                return InvalidType(field, count switch { 0 => "undefined", 1 => "File", _ => "array" });
            }
            return (Read("core"), Read("rom"));
        }
    }
}
