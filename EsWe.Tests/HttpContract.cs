global using System.Text;
global using System.Text.Json;
global using Xunit;
global using static EsWe.Tests.HttpContract;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace EsWe.Tests;

internal static class HttpContract
{
    public static async Task<HttpResponseMessage> Request(this HttpClient client, string method, string path,
        object? body = null, int status = 200, params (string Name, string Value)[] headers)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = body switch
            {
                null => null,
                HttpContent content => content,
                _ => JsonContent.Create(body, options: JsonSerializerOptions.Default)
            }
        };
        foreach (var (name, value) in headers)
            Assert.True(request.Headers.TryAddWithoutValidation(name, value), name);
        var response = await client.SendAsync(request);
        if ((int)response.StatusCode != status)
        {
            using (response)
            {
                var text = await response.Content.ReadAsStringAsync();
                Assert.Fail($"{method} {path}: expected {status}, got {(int)response.StatusCode} " +
                    $"{response.Headers.Location} {text[..Math.Min(text.Length, 500)]}");
            }
        }
        return response;
    }

    public static async Task<JsonElement> Api(this HttpClient client, string method, string path,
        object? body = null, int status = 200, params (string Name, string Value)[] headers)
    {
        using var response = await client.Request(method, "api/v1/" + path, body, status, headers);
        if (path.StartsWith("collections", StringComparison.Ordinal) || path.StartsWith("page?", StringComparison.Ordinal)
            || path.Contains("/in-game-save", StringComparison.Ordinal)
            || (method == "GET" && status == 200 && (path == "mounted-library/hidden" || path.Contains("/match?", StringComparison.Ordinal))))
            response.Private();
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 0, $"{method} {path} must return JSON, not an empty body");
        return JsonSerializer.Deserialize<JsonElement>(bytes);
    }

    public static Task<JsonElement> Get(this HttpClient client, string path) => client.Api("GET", path);

    public static Task<JsonElement> Page(this HttpClient client, string path, int status = 200) =>
        client.Api("GET", "page?path=" + Uri.EscapeDataString(path), status: status);

    public static async Task Redirect(this HttpClient client, string path, string destination, int status = 302)
    {
        using var response = await client.Request("GET", path, status: status);
        Assert.Equal(destination, response.Headers.Location?.OriginalString);
    }

    public static async Task Error(this HttpClient client, string method, string path, int status,
        string message, object? body = null, params (string Name, string Value)[] headers) =>
        (await client.Api(method, path, body, status, headers)).Is(new { message });

    public static async Task Invalid(this HttpClient client, string method, string path, object? body = null,
        string? field = null, params (string Name, string Value)[] headers)
    {
        var result = await client.Api(method, path, body, 400, headers);
        result.Fields("success", "error");
        Assert.False(result.GetProperty("success").GetBoolean());
        var error = result.GetProperty("error");
        Assert.Equal("ZodError", error.Text("name"));
        using var issues = JsonDocument.Parse(error.Text("message"));
        Assert.Contains(issues.RootElement.EnumerateArray(), issue =>
            issue.Text("code").Length > 0 && issue.Text("message").Length > 0 &&
            (field is null || issue.GetProperty("path").EnumerateArray().Any(part => part.GetString() == field)));
    }

    public static void Private(this HttpResponseMessage response)
    {
        Assert.True(response.Headers.CacheControl?.Private, $"Expected private: {response.RequestMessage?.RequestUri}");
        Assert.True(response.Headers.CacheControl?.NoStore, $"Expected no-store: {response.RequestMessage?.RequestUri}");
    }

    public static void Is(this JsonElement actual, object? expected)
    {
        var expectedJson = JsonSerializer.SerializeToElement(expected);
        if (!JsonElement.DeepEquals(expectedJson, actual))
            Assert.Fail($"Expected {expectedJson.GetRawText()}, got {actual.GetRawText()}");
    }

    public static void Fields(this JsonElement value, params string[] keys) =>
        Assert.Equal(keys.Order(StringComparer.Ordinal), value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));

    public static string Text(this JsonElement value, string key) =>
        value.GetProperty(key).GetString() ?? throw new InvalidOperationException($"Unexpected null {key}");

    public static long Timestamp(this JsonElement value, string key)
    {
        Assert.Matches(@"^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d\.\d{3}Z$", value.Text(key));
        return value.GetProperty(key).GetDateTimeOffset().ToUnixTimeMilliseconds();
    }

    public static JsonElement Single(this JsonElement array) => Assert.Single(array.EnumerateArray());

    public static JsonElement Rom(this JsonElement list, string name) =>
        Assert.Single(list.GetProperty("roms").EnumerateArray(), rom => rom.Text("fileName") == name);

    public static FormUrlEncodedContent Form(params (string Name, string Value)[] fields) =>
        new(fields.Select(p => KeyValuePair.Create(p.Name, p.Value)));

    public static MultipartFormDataContent Upload(string name, byte[] bytes, string? platform = "nes")
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(bytes), "file", name } };
        if (platform is not null) form.Add(new StringContent(platform), "platform");
        return form;
    }

    public static Task<JsonElement> UploadRom(this HttpClient client, string name = "Pulse.nes", byte[]? bytes = null,
        string platform = "nes") => client.Api("POST", "roms", Upload(name, bytes ?? Cartridge(), platform));

    public static MultipartFormDataContent State(string rom, string type = "manual", string core = "fceumm",
        int? disc = null, string? revision = null)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(rom), "rom" }, { new StringContent(type), "type" }, { new StringContent(core), "core" },
            { new ByteArrayContent([0, 7, 255, 2]), "state", "snapshot.bin" },
            { new ByteArrayContent(Png), "thumbnail", "screen.png" }
        };
        if (disc is not null) form.Add(new StringContent(disc.Value.ToString()), "disc");
        if (revision is not null) form.Add(new StringContent(revision), "playlistRevision");
        return form;
    }

    public static byte[] Cartridge()
    {
        // Synthetic iNES, MMC1 with battery-backed RAM; contains no game code.
        var bytes = new byte[16 + 16 * 1024];
        "NES\x1a\x01\x00\x12"u8.CopyTo(bytes);
        return bytes;
    }

    public static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAUAAAAHCAIAAABPxRC5AAAAIUlEQVR4nGP4uEtFzCAJgoBsBmQOkGRA5kD5yFoYSNQPAGzJIVgFx+BDAAAAAElFTkSuQmCC");
    public static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string FileUrl(string id) => "files/" + Uri.EscapeDataString(id);

    public static async Task Bytes(this HttpClient client, string path, byte[] expected, string? mime = null)
    {
        using var response = await client.Request("GET", "api/v1/" + path);
        response.Private();
        Assert.NotNull(response.Headers.ETag);
        if (mime is not null)
        {
            Assert.Equal(mime, response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
            Assert.Equal(expected.Length, response.Content.Headers.ContentLength);
        }
        Assert.Equal(expected, await response.Content.ReadAsByteArrayAsync());
    }
}
