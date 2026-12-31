using System.Net;
using Dapper;
using Microsoft.AspNetCore.DataProtection;

namespace EsWe.Service;

internal static partial class Api
{
    private static readonly object ImpersonatorKey = new();
    private static readonly object AuthModeKey = new();

    internal static void AddAuth(WebApplicationBuilder builder, EsWeOptions options)
    {
        if (options.AuthMode is "authentik" or "split")
            ValidateProxySettings(options);

        if (options.AuthMode is "oidc" or "supabase")
        {
            builder.Services.AddDataProtection()
                .SetApplicationName("EsWe.Service")
                .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(options.DataDirectory, ".auth")));
        }

        if (options.AuthMode == "oidc")
            AddOidc(builder.Services, options);
        if (options.AuthMode == "supabase")
            AddSupabase(builder.Services, options);
    }

    internal static void UseAuth(WebApplication app)
    {
        var options = app.Services.GetRequiredService<EsWeOptions>();
        app.Use(async (c, next) =>
        {
            var path = c.Request.Path;
            c.Response.OnStarting(() =>
            {
                if (options.AuthMode is "authentik" or "split" || c.Response.Headers.ContainsKey("Set-Cookie") ||
                    path.StartsWithSegments("/login") || path.StartsWithSegments("/logout"))
                    c.Response.Headers.CacheControl = "private, no-store";
                return Task.CompletedTask;
            });

            if (options.AuthMode == "oidc" && path.StartsWithSegments("/login/oidc"))
            {
                if (IsSecureAuthRequest(c))
                    c.Request.Scheme = Uri.UriSchemeHttps;
                if (path == OidcCallback && !HasOidcState(c))
                {
                    OidcFailure(c, missingState: true);
                    return;
                }
            }

            if (options.AuthMode == "supabase" && HttpMethods.IsGet(c.Request.Method) &&
                (path == "/login" || path == "/login/") && c.Request.Query.ContainsKey("code"))
            {
                await ExchangeGoogleCodeAsync(c);
                return;
            }

            await next(c);
        });

        if (options.AuthMode == "oidc")
            app.UseAuthentication();
    }

    internal static void MapAuth(WebApplication app, RouteGroupBuilder api)
    {
        api.MapPost("/auth/login", LoginAsync);
        api.MapPost("/auth/register", RegisterAsync);
        api.MapPatch("/auth/password", ChangePasswordAsync);
        api.MapGet("/users/current", CurrentAccount);
        api.MapGet("/users", ListUsers);
        api.MapPost("/users", AddUserAsync);
        api.MapPatch("/users/{id}", UpdateUserAsync);
        api.MapDelete("/users/{id}", DeleteUser);

        app.MapGet("/login/oidc", LoginOidcAsync);
        // The OpenID Connect handler consumes callbacks when enabled.
        app.MapGet("/login/oidc/callback", (HttpContext c) => Results.Redirect(AuthPath(Options(c), "/login")));
        app.MapGet("/login/google", LoginGoogle);
        app.MapMethods("/logout", [HttpMethods.Get, HttpMethods.Head], LogoutAsync);
    }

    private static IResult CurrentAccount(HttpContext c)
    {
        if (c.Items[ImpersonatorKey] is UserInfo original)
            return Results.Json(original);
        if (Current(c) is not { } user)
            return Results.Text("", "application/json");
        if (SupabaseCreatedAt(c) is string created)
            return Results.Json(new { user.Id, user.Username, user.LibraryMode, created_at = created });
        return Results.Json(user);
    }

    internal static string EffectiveAuthMode(HttpContext c)
    {
        if (c.Items[AuthModeKey] is string mode)
            return mode;

        var options = Options(c);
        var resolved = options.AuthMode switch
        {
            "split" => IsTrustedLocal(c, options) ? "local" : "authentik",
            "default" => "local",
            _ => options.AuthMode
        };
        c.Items[AuthModeKey] = resolved;
        return resolved;
    }

    internal static async Task<UserInfo?> ResolveUserAsync(HttpContext c)
    {
        var mode = EffectiveAuthMode(c);
        try
        {
            if (mode == "authentik")
                return ResolveAuthentikUser(c);
        }
        finally
        {
            c.Request.Headers.Remove(ProxySecretHeader);
        }

        var user = mode == "supabase" ? await ResolveSupabaseUserAsync(c) : ResolveSession(c, mode);
        if (user is null || !Options(c).SuperviserUserIds.Split(',').Contains(user.Id))
            return user;

        var target = c.Request.Cookies["temp-user-id"] ?? c.Request.Query["temp-user-id"].FirstOrDefault();
        if (string.IsNullOrEmpty(target) || target == user.Id)
            return user;

        UserInfo? temporary;
        if (mode == "supabase")
        {
            temporary = await GetSupabaseSupervisedUserAsync(c, target);
        }
        else
        {
            using var db = Open(c);
            temporary = db.ExecuteScalar<bool>($"SELECT EXISTS(SELECT 1 FROM users WHERE id = @target AND {ManagedUsers})",
                new { target, AuthentikIssuer }) ? new UserInfo(target, "", 0) : null;
        }

        if (temporary is null)
            return user;
        c.Items[ImpersonatorKey] = user;
        return temporary;
    }

    private static async ValueTask<IResult> LogoutAsync(HttpContext c)
    {
        var options = Options(c);
        var mode = EffectiveAuthMode(c);
        if (mode == "authentik")
            return Results.Redirect(AuthentikLogout(options));
        if (mode == "supabase")
            await LogoutSupabaseAsync(c);
        else if (SessionToken(c) is { Length: > 0 } token)
        {
            using var db = Open(c);
            db.Execute("""
                UPDATE sessions SET status = 0, updated_at = @now
                WHERE token = @token AND status = 1 AND authentication_method = @method
                """, new { token, now = Now(), method = SessionMethod(mode) });
            c.Response.Cookies.Delete("token", SessionCookieOptions(c));
        }
        return Results.Redirect(options.BaseUrl);
    }

    private static string AuthPath(EsWeOptions options, string path) =>
        options.BaseUrl == "/" ? path : options.BaseUrl + path;

    internal static string SafeAuthRedirect(HttpContext c, string? value)
    {
        var options = Options(c);
        var fallback = AuthPath(options, "/library");
        if (string.IsNullOrEmpty(value) || !value.StartsWith('/') || value.StartsWith("//", StringComparison.Ordinal) ||
            value.Contains('\\') || value.Any(char.IsControl) ||
            !Uri.TryCreate(new Uri("https://auth.invalid"), value, out var uri) || uri.Host != "auth.invalid")
            return fallback;

        var prefix = options.BaseUrl == "/" ? "" : options.BaseUrl;
        var path = uri.AbsolutePath;
        if (path == prefix)
            path += "/";
        // A normalized path must still be app-relative after removing the deployment prefix.
        if (!path.StartsWith(prefix + "/", StringComparison.Ordinal) ||
            path.StartsWith(prefix + "//", StringComparison.Ordinal) ||
            path.StartsWith(prefix + "/%2f", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(prefix + "/%5c", StringComparison.OrdinalIgnoreCase))
            return fallback;
        return path + uri.Query + uri.Fragment;
    }

    private static string? FirstForwarded(HttpContext c, string name) =>
        c.Request.Headers[name].FirstOrDefault()?.Split(',', 2)[0].Trim();

    private static bool IsSecureAuthRequest(HttpContext c) =>
        c.Request.IsHttps || FirstForwarded(c, "X-Forwarded-Proto") == "https" ||
        (Options(c).AuthMode == "oidc" && Options(c).OidcRedirectUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

    private static string PublicAuthOrigin(HttpContext c)
    {
        var host = c.Request.Host;
        var forwarded = FirstForwarded(c, "X-Forwarded-Host");
        if (!string.IsNullOrEmpty(forwarded) && forwarded.IndexOfAny(['/', '\\', '@', '#', '?']) < 0 &&
            Uri.TryCreate("https://" + forwarded, UriKind.Absolute, out var url) &&
            (url.Host.Equals(host.Host, StringComparison.OrdinalIgnoreCase) ||
             c.Connection.RemoteIpAddress is { } peer && IPAddress.IsLoopback(peer)))
            host = HostString.FromUriComponent(forwarded);

        return (IsSecureAuthRequest(c) ? "https://" : "http://") + host.ToUriComponent();
    }
}
