using System.Globalization;
using Microsoft.Extensions.Primitives;

namespace EsWe.Service;

internal static partial class Api
{
    // The browser distinguishes field validation results from API errors with a top-level message.
    private sealed class RomInput(Func<string, StringValues> read, IFormFileCollection? files = null)
    {
        private readonly List<object> issues = [];

        internal static RomInput Query(HttpContext c) => new(key =>
            c.Request.Query.Keys.Contains(key, StringComparer.Ordinal) ? c.Request.Query[key] : default);

        internal static async Task<RomInput> FormAsync(HttpContext c)
        {
            if (!c.Request.HasFormContentType)
                return new RomInput(_ => default);
            try
            {
                var form = await c.Request.ReadFormAsync(c.RequestAborted);
                return new RomInput(key => form.Keys.Contains(key, StringComparer.Ordinal) ? form[key] : default, form.Files);
            }
            catch (InvalidDataException)
            {
                throw new ApiError(400, "Malformed FormData request.");
            }
        }

        internal IResult? Failure => issues.Count == 0 ? null : InvalidFields(issues);

        internal IFormFile? File()
        {
            var uploads = files?.Where(file => file.Name == "file").ToArray() ?? [];
            var count = uploads.Length + read("file").Count;
            if (uploads.Length == 1 && count == 1)
                return uploads[0];
            var received = count switch { 0 => "undefined", 1 => "string", _ => "array" };
            issues.Add(new
            {
                code = "invalid_type",
                expected = "File",
                path = new[] { "file" },
                message = $"Invalid input: expected File, received {received}"
            });
            return null;
        }

        internal string? Text(string key, bool required = false)
        {
            var values = read(key);
            var count = values.Count + (files?.Count(file => file.Name == key) ?? 0);
            if (count == 0 && !required)
                return null;
            if (count != 1 || values.Count != 1)
            {
                var received = count switch { 0 => "undefined", 1 => "File", _ => "array" };
                issues.Add(new
                {
                    expected = "string",
                    code = "invalid_type",
                    path = new[] { key },
                    message = $"Invalid input: expected string, received {received}"
                });
                return null;
            }
            if (required && values[0] == "")
            {
                issues.Add(new
                {
                    origin = "string",
                    code = "too_small",
                    minimum = 1,
                    inclusive = true,
                    path = new[] { key },
                    message = "Too small: expected string to have >=1 characters"
                });
                return null;
            }
            return values[0];
        }

        internal string? Platform(bool upload)
        {
            var values = read("platform");
            if (files?.Any(file => file.Name == "platform") != true)
            {
                if (!upload && values.Count == 0)
                    return null;
                if (values.Count == 1 && values[0] is { } value && (upload ? UploadPlatform(value) : KnownPlatform(value)))
                    return value;
            }
            issues.Add(new { code = "custom", path = new[] { "platform" }, message = "Invalid input" });
            return null;
        }

        internal double Number(string key, double fallback)
        {
            var values = read(key);
            if (values.Count == 0)
                return fallback;
            var number = RomNumber(values.ToString());
            if (double.IsFinite(number))
                return number;
            var received = number.ToString(CultureInfo.InvariantCulture);
            issues.Add(new
            {
                expected = "number",
                code = "invalid_type",
                received,
                path = new[] { key },
                message = $"Invalid input: expected number, received {received}"
            });
            return fallback;
        }
    }

    private static double RomNumber(string value)
    {
        value = value.Trim();
        if (value.Length == 0)
            return 0;
        if (value.Length > 2 && value[0] == '0')
        {
            var radix = char.ToLowerInvariant(value[1]) switch { 'x' => 16, 'o' => 8, 'b' => 2, _ => 0 };
            if (radix != 0)
            {
                double result = 0;
                foreach (var ch in value.AsSpan(2))
                {
                    var digit = "0123456789abcdef".IndexOf(char.ToLowerInvariant(ch));
                    if (digit < 0 || digit >= radix)
                        return double.NaN;
                    result = result * radix + digit;
                }
                return result;
            }
        }
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed : double.NaN;
    }
}
