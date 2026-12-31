using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace EsWe.Service;

internal static partial class Api
{
    private const string SupabaseSessionCookie = "eswe-supabase";
    private const string GoogleFlowCookie = "eswe-google-pkce";
    private static readonly TimeSpan SupabaseSessionAge = TimeSpan.FromDays(400);
    private static readonly ChunkingCookieManager SupabaseCookies = new();
    private static readonly object SupabaseAccessKey = new();
    private static readonly object SupabaseCreatedAtKey = new();

    internal static string? SupabaseCreatedAt(HttpContext c) => c.Items[SupabaseCreatedAtKey] as string;

    private sealed record GoogleFlow(string Verifier, string Redirect);

    private sealed record SupabaseSession(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string RefreshToken);

    private static void AddSupabase(IServiceCollection services, EsWeOptions settings)
    {
        ProviderUrl(settings.SupabaseUrl, "SUPABASE_URL");
        services.AddHttpClient("supabase", client =>
        {
            client.BaseAddress = new Uri(settings.SupabaseUrl.TrimEnd('/') + "/auth/v1/");
            client.DefaultRequestHeaders.Add("apikey", settings.SupabaseAnonKey);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.SupabaseAnonKey);
            client.Timeout = TimeSpan.FromSeconds(15);
            client.MaxResponseContentBufferSize = 1_048_576;
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        });
    }

    private static ITimeLimitedDataProtector SupabaseProtector(HttpContext c, string cookie) =>
        c.RequestServices.GetRequiredService<IDataProtectionProvider>()
            .CreateProtector("Supabase", Options(c).SupabaseUrl, Options(c).BaseUrl, cookie).ToTimeLimitedDataProtector();

    private static CookieOptions SupabaseCookieOptions(HttpContext c) => new()
    {
        Path = Options(c).BaseUrl,
        SameSite = SameSiteMode.Lax,
        Secure = IsSecureAuthRequest(c),
        HttpOnly = true
    };

    private static void SetSupabaseCookie<T>(HttpContext c, string name, T value, TimeSpan lifetime)
    {
        var cookie = SupabaseCookieOptions(c);
        cookie.MaxAge = lifetime;
        var data = SupabaseProtector(c, name).Protect(JsonSerializer.Serialize(value), lifetime);
        SupabaseCookies.AppendResponseCookie(c, name, data, cookie);
    }

    private static T? GetSupabaseCookie<T>(HttpContext c, string name) where T : class
    {
        try
        {
            var data = SupabaseCookies.GetRequestCookie(c, name);
            return data is null ? null : JsonSerializer.Deserialize<T>(SupabaseProtector(c, name).Unprotect(data));
        }
        catch (Exception e) when (e is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    private static string LegacySupabaseKey(HttpContext c) =>
        "sb-" + new Uri(Options(c).SupabaseUrl).Host.Split('.')[0] + "-auth-token";

    private static SupabaseSession? LegacySupabaseSession(HttpContext c)
    {
        // @supabase/ssr stores either one cookie or numbered chunks. Never trust its embedded user.
        var key = LegacySupabaseKey(c);
        var cookies = c.Request.Cookies;
        var value = cookies[key];
        if (string.IsNullOrEmpty(value))
        {
            var parts = new StringBuilder();
            for (var i = 0; cookies[$"{key}.{i}"] is { Length: > 0 } chunk; ++i)
                parts.Append(chunk);
            value = parts.ToString();
        }
        if (value.Length == 0)
            return null;
        try
        {
            if (value.StartsWith("base64-", StringComparison.Ordinal))
                return JsonSerializer.Deserialize<SupabaseSession>(Base64Url.DecodeFromChars(value.AsSpan(7)));
            return JsonSerializer.Deserialize<SupabaseSession>(value);
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return null;
        }
    }

    private static void RemoveLegacySupabaseCookies(HttpContext c)
    {
        var key = LegacySupabaseKey(c);
        foreach (var name in c.Request.Cookies.Keys)
        {
            if (name == key || name.StartsWith(key + ".", StringComparison.Ordinal) && int.TryParse(name.AsSpan(key.Length + 1), out _))
                c.Response.Cookies.Delete(name, SupabaseCookieOptions(c));
        }
    }

    private static async Task<(HttpStatusCode Status, JsonObject? Data)> SupabaseRequestAsync(
        HttpContext c, HttpMethod method, string path, string? accessToken = null, object? body = null)
    {
        using var client = c.RequestServices.GetRequiredService<IHttpClientFactory>().CreateClient("supabase");
        using var request = new HttpRequestMessage(method, path);
        if (accessToken != null)
        {
            if (accessToken.Length == 0 || accessToken.Any(ch => ch is < '!' or > '~'))
                return (HttpStatusCode.Unauthorized, null);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }
        if (body != null)
            request.Content = JsonContent.Create(body);
        try
        {
            using var response = await client.SendAsync(request, c.RequestAborted);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength == 0 ||
                response.StatusCode == HttpStatusCode.NoContent)
                return (response.StatusCode, null);
            var data = await response.Content.ReadFromJsonAsync<JsonObject>(c.RequestAborted);
            return (response.StatusCode, data);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or NotSupportedException ||
                                  e is OperationCanceledException && !c.RequestAborted.IsCancellationRequested)
        {
            return (HttpStatusCode.ServiceUnavailable, null);
        }
    }

    private static string? SupabaseField(JsonObject? data, string name) =>
        data?[name] is JsonValue node && node.TryGetValue<string>(out var value) && !string.IsNullOrWhiteSpace(value)
            ? value : null;

    private static async Task<SupabaseSession?> GetSupabaseTokensAsync(HttpContext c, string grant, object body)
    {
        var (_, data) = await SupabaseRequestAsync(c, HttpMethod.Post, "token?grant_type=" + grant, body: body);
        var access = SupabaseField(data, "access_token");
        var refresh = SupabaseField(data, "refresh_token");
        return access != null && refresh != null ? new SupabaseSession(access, refresh) : null;
    }

    private static UserInfo? SupabaseUser(JsonObject? data)
    {
        var id = SupabaseField(data, "id");
        if (id == null)
            return null;
        var metadata = data?["user_metadata"] as JsonObject;
        var name = SupabaseField(metadata, "preferred_username") ?? SupabaseField(metadata, "name") ??
            SupabaseField(metadata, "full_name") ?? SupabaseField(data, "email") ?? id;
        return new UserInfo(id, name, 0);
    }

    private static async Task<UserInfo?> ResolveSupabaseUserAsync(HttpContext c)
    {
        var bearer = c.Request.Headers.ContainsKey("Authorization");
        if (bearer && (c.Request.Headers.Authorization.Count != 1 ||
            c.Request.Headers.Authorization[0]?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) != true))
            return null;
        var migrate = !bearer && !c.Request.Cookies.ContainsKey(SupabaseSessionCookie);
        var session = bearer ? new SupabaseSession(SessionToken(c) ?? "", "") :
            migrate ? LegacySupabaseSession(c) : GetSupabaseCookie<SupabaseSession>(c, SupabaseSessionCookie);
        if (string.IsNullOrEmpty(session?.AccessToken))
            return null;

        var (status, data) = await SupabaseRequestAsync(c, HttpMethod.Get, "user", session.AccessToken);
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && !string.IsNullOrEmpty(session.RefreshToken))
        {
            session = await GetSupabaseTokensAsync(c, "refresh_token", new { refresh_token = session.RefreshToken });
            if (session == null)
                return null;
            (_, data) = await SupabaseRequestAsync(c, HttpMethod.Get, "user", session.AccessToken);
            migrate = true;
        }

        var user = SupabaseUser(data);
        if (user == null)
            return null;
        c.Items[SupabaseCreatedAtKey] = SupabaseField(data, "created_at");
        if (c.Request.Path.StartsWithSegments("/logout"))
            c.Items[SupabaseAccessKey] = session.AccessToken;
        else if (migrate)
        {
            SetSupabaseCookie(c, SupabaseSessionCookie, session, SupabaseSessionAge);
            RemoveLegacySupabaseCookies(c);
        }
        return user;
    }

    private static async Task<UserInfo?> GetSupabaseSupervisedUserAsync(HttpContext c, string target)
    {
        if (!Guid.TryParseExact(target, "D", out var id))
            return null;
        var (_, data) = await SupabaseRequestAsync(c, HttpMethod.Get, $"admin/users/{id:D}", Options(c).SupabaseAnonKey);
        var user = SupabaseUser(data);
        if (user?.Id != target)
            return null;
        c.Items[SupabaseCreatedAtKey] = SupabaseField(data, "created_at");
        return user;
    }

    private static IResult LoginGoogle(HttpContext c)
    {
        var options = Options(c);
        if (EffectiveAuthMode(c) != "supabase")
            return Results.Redirect(options.BaseUrl);
        var redirect = SafeAuthRedirect(c, c.Request.Query["redirect_to"]);
        if (Current(c) != null)
            return Results.Redirect(redirect);
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var callback = PublicAuthOrigin(c) + AuthPath(options, "/login");
        SetSupabaseCookie(c, GoogleFlowCookie, new GoogleFlow(verifier, redirect), AuthFlowLifetime);
        var url = QueryHelpers.AddQueryString(options.SupabaseUrl.TrimEnd('/') + "/auth/v1/authorize",
            new Dictionary<string, string?>
            {
                ["provider"] = "google",
                ["redirect_to"] = QueryHelpers.AddQueryString(callback, "redirect_to", redirect),
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "s256"
            });
        return Results.Redirect(url);
    }

    private static async Task ExchangeGoogleCodeAsync(HttpContext c)
    {
        var flow = GetSupabaseCookie<GoogleFlow>(c, GoogleFlowCookie);
        SupabaseCookies.DeleteCookie(c, GoogleFlowCookie, SupabaseCookieOptions(c));
        var code = c.Request.Query["code"];
        if (flow != null && code.Count == 1 && !string.IsNullOrEmpty(code[0]))
        {
            var session = await GetSupabaseTokensAsync(c, "pkce", new { auth_code = code[0], code_verifier = flow.Verifier });
            if (session != null)
            {
                SetSupabaseCookie(c, SupabaseSessionCookie, session, SupabaseSessionAge);
                RemoveLegacySupabaseCookies(c);
                c.Response.Redirect(SafeAuthRedirect(c, flow.Redirect));
                return;
            }
        }
        c.Response.Redirect(AuthPath(Options(c), "/login?error=oauth_callback_failed"));
    }

    private static async Task LogoutSupabaseAsync(HttpContext c)
    {
        if (c.Items[SupabaseAccessKey] is string token)
            await SupabaseRequestAsync(c, HttpMethod.Post, "logout?scope=global", token);
        SupabaseCookies.DeleteCookie(c, SupabaseSessionCookie, SupabaseCookieOptions(c));
        SupabaseCookies.DeleteCookie(c, GoogleFlowCookie, SupabaseCookieOptions(c));
        RemoveLegacySupabaseCookies(c);
    }
}
