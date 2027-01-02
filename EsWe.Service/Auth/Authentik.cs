using System.Net;
using System.Security.Cryptography;
using System.Text;
using Dapper;

namespace EsWe.Service;

internal static partial class Api
{
    internal const string AuthentikIssuer = "urn:retroassembly:authentik:forward-auth";
    private const string ProxySecretHeader = "X-RetroAssembly-Proxy-Secret";
    private static readonly object AuthentikAdminKey = new();
    private static readonly string[] ForwardingHeaders =
    [
        "Forwarded", "Via", "Proxy-", "CF-Connecting-IP", "True-Client-IP", "X-Forwarded",
        "X-Real-IP", "X-Proxy-", "X-Original-", "X-Client-IP", "X-Auth-Request-", "X-Remote-User",
        "X-RetroAssembly-Proxy-"
    ];

    internal static bool AuthentikAdmin(HttpContext c) => c.Items[AuthentikAdminKey] is true;

    private static bool ValidProxySecret(string value) =>
        value.Length >= 32 && value.Trim() == value && value.All(ch => ch is >= ' ' and <= '~');

    private static bool ValidAuthentikUid(string? value) =>
        !string.IsNullOrEmpty(value) && value.All(ch => ch is >= '!' and <= '~' and not (',' or '|'));

    private static bool ValidAuthentikName(string? value) =>
        !string.IsNullOrEmpty(value) && value.Trim() == value && !value.Any(ch => char.IsControl(ch) || ch is ',' or '|');

    private static void ValidateProxySettings(EsWeOptions options)
    {
        if (options.AuthentikRequireProxySecret && !ValidProxySecret(options.AuthentikProxySecret))
            throw new InvalidOperationException("AUTHENTIK_PROXY_SECRET must contain at least 32 printable ASCII characters");
        if (options.LocalProxySecret != "")
        {
            if (options.AuthMode != "split")
                throw new InvalidOperationException("LOCAL_PROXY_SECRET is only supported in split mode");
            if (!ValidProxySecret(options.LocalProxySecret))
                throw new InvalidOperationException("LOCAL_PROXY_SECRET must contain at least 32 printable ASCII characters");
            if (options.AuthentikRequireProxySecret && options.LocalProxySecret == options.AuthentikProxySecret)
                throw new InvalidOperationException("The local and Authentik proxy secrets must be different");
        }
        if (options.AuthentikAdminUid != "" && !ValidAuthentikUid(options.AuthentikAdminUid))
            throw new InvalidOperationException("Invalid AUTHENTIK_ADMIN_UID");
        if (options.AuthentikRequiredGroup != "" && !ValidAuthentikName(options.AuthentikRequiredGroup))
            throw new InvalidOperationException("AUTHENTIK_REQUIRED_GROUP must be one group name");
        if (!ValidAuthentikLogout(AuthentikLogout(options)))
            throw new InvalidOperationException("AUTHENTIK_LOGOUT_URL must be an HTTPS URL or a safe origin-relative path");
    }

    private static string AuthentikLogout(EsWeOptions options) =>
        options.AuthentikLogoutUrl == "" ? "/outpost.goauthentik.io/sign_out" : options.AuthentikLogoutUrl;

    private static bool ValidAuthentikLogout(string value)
    {
        if (value.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch == '\\'))
            return false;
        if (!value.StartsWith('/'))
            return value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && value.Length > 8 && value[8] != '/' &&
                Uri.TryCreate(value, UriKind.Absolute, out var absolute) && absolute.UserInfo == "" && absolute.Host != "";

        var path = value.Split('?', '#')[0];
        return !path.StartsWith("//", StringComparison.Ordinal) &&
            Uri.TryCreate(new Uri("https://auth.invalid"), value, out var local) && local.AbsolutePath == path &&
            !path.Contains("%2f", StringComparison.OrdinalIgnoreCase) && !path.Contains("%5c", StringComparison.OrdinalIgnoreCase) &&
            !path.Contains("%0a", StringComparison.OrdinalIgnoreCase) && !path.Contains("%0d", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ProxyHeader(HttpContext c, string header) =>
        c.Request.Headers.TryGetValue(header, out var values) && values.Count == 1 ? values[0] : null;

    private static bool HasProxySecret(HttpContext c, string secret) =>
        secret != "" && ProxyHeader(c, ProxySecretHeader) is { } provided &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(secret));

    private static bool IsTrustedLocal(HttpContext c, EsWeOptions options)
    {
        var headers = c.Request.Headers;
        if (headers.Keys.Any(key => key.StartsWith("X-Authentik-", StringComparison.OrdinalIgnoreCase)))
            return false;
        if (headers.ContainsKey(ProxySecretHeader))
            return HasProxySecret(c, options.LocalProxySecret);

        // Neither a client-supplied Host nor a forwarded address can establish a local connection.
        if (c.Connection.RemoteIpAddress is not { } peer || !IPAddress.IsLoopback(peer) ||
            headers.Keys.Any(key => ForwardingHeaders.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))))
            return false;
        var host = c.Request.Host.Host;
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    }

    private static UserInfo ResolveAuthentikUser(HttpContext c)
    {
        var options = Options(c);
        var uid = ProxyHeader(c, "X-Authentik-Uid");
        var username = ProxyHeader(c, "X-Authentik-Username");
        if ((options.AuthentikRequireProxySecret && !HasProxySecret(c, options.AuthentikProxySecret)) ||
            uid is null || username is null || !ValidAuthentikUid(uid) || !ValidAuthentikName(username))
            throw new ApiError(401, "Authentication required");
        if (options.AuthentikRequiredGroup != "" &&
            ProxyHeader(c, "X-Authentik-Groups")?.Split('|').Contains(options.AuthentikRequiredGroup) != true)
            throw new ApiError(403, "Forbidden");

        using var db = Open(c);
        var id = LinkedAccount(db, AuthentikIssuer, uid)?.Id;
        if (id is null)
        {
            using var tx = db.BeginTransaction();
            id = LinkedAccount(db, AuthentikIssuer, uid, tx)?.Id;
            if (id is null)
            {
                // Only the stable UID identifies this account, never the mutable proxy display name.
                id = Id();
                db.Execute("""
                    INSERT INTO users (id, created_at, updated_at, username)
                    VALUES (@id, @now, @now, @name)
                    """, new { id, now = Now(), name = "authentik:" + id }, tx);
                LinkIdentity(db, tx, id, AuthentikIssuer, uid);
            }
            tx.Commit();
        }

        c.Items[AuthentikAdminKey] = uid == options.AuthentikAdminUid;
        return new UserInfo(id, username, 0);
    }
}
