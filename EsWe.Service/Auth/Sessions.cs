using System.Buffers.Text;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal static partial class Api
{
    private const long LocalSessionAge = 30L * 24 * 60 * 60 * 1000;
    private const long RenewalWindow = 24 * 60 * 60 * 1000;
    private const long ActivityInterval = 5 * 60 * 1000;

    private static string SessionMethod(string mode) => mode == "oidc" ? "oidc" : "password";

    private static string? SessionToken(HttpContext c)
    {
        var authorization = c.Request.Headers.Authorization;
        if (authorization.Count == 0)
            return c.Request.Cookies["token"];
        if (authorization.Count != 1 || authorization[0] is not { } value)
            return null;
        return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value[7..] : value;
    }

    private static CookieOptions SessionCookieOptions(HttpContext c) => new()
    {
        HttpOnly = true,
        Path = Options(c).BaseUrl,
        SameSite = SameSiteMode.Strict,
        Secure = IsSecureAuthRequest(c)
    };

    private static void SetSessionCookie(HttpContext c, string token, long expiresAt)
    {
        var cookie = SessionCookieOptions(c);
        cookie.Expires = DateTimeOffset.FromUnixTimeMilliseconds(expiresAt);
        c.Response.Cookies.Append("token", token, cookie);
    }

    private sealed class ActiveSession
    {
        public required string UserId { get; init; }
        public required string Username { get; init; }
        public int LibraryMode { get; init; }
        public long ExpiresAt { get; init; }
        public long LastActivityAt { get; init; }
    }

    private static UserInfo? ResolveSession(HttpContext c, string mode)
    {
        if (SessionToken(c) is not { Length: > 0 } token)
            return null;

        var now = Now();
        var method = SessionMethod(mode);
        using var db = Open(c);
        var session = db.QuerySingleOrDefault<ActiveSession>($"""
            SELECT s.user_id, users.username, users.library_mode, s.expires_at, s.last_activity_at
            FROM sessions s JOIN users ON users.id = s.user_id
            WHERE s.token = @token AND s.status = 1 AND s.expires_at > @now
              AND s.authentication_method = @method AND {ManagedUsers}
            """, new { token, now, method, AuthentikIssuer });
        if (session is null)
            return null;

        var renew = mode == "local" && session.ExpiresAt - now <= RenewalWindow;
        var active = now - session.LastActivityAt >= ActivityInterval;
        if (renew || active)
        {
            var expires = renew ? now + LocalSessionAge : session.ExpiresAt;
            var last = active ? now : session.LastActivityAt;
            var updated = db.Execute("""
                UPDATE sessions SET updated_at = @now, last_activity_at = max(last_activity_at, @last),
                    expires_at = max(expires_at, @expires)
                WHERE token = @token AND status = 1 AND expires_at > @now AND authentication_method = @method
                """, new { token, now, expires, last, method });
            if (updated == 0)
                return null;
            if (renew && !c.Request.Headers.ContainsKey("Authorization") && !c.Request.Path.StartsWithSegments("/logout"))
                SetSessionCookie(c, token, expires);
        }
        return new UserInfo(session.UserId, session.Username, session.LibraryMode);
    }

    private static SessionRow CreateSession(HttpContext c, SqliteConnection db, SqliteTransaction tx, string userId)
    {
        var now = Now();
        var mode = EffectiveAuthMode(c);
        var session = new SessionRow
        {
            Id = Id(),
            UserId = userId,
            Token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32)),
            CreatedAt = now,
            UpdatedAt = now,
            LastActivityAt = now,
            ExpiresAt = now + (mode == "oidc" ? Options(c).OidcSessionMaxAge : LocalSessionAge),
            AuthenticationMethod = SessionMethod(mode),
            Ip = c.Connection.RemoteIpAddress?.ToString(),
            UserAgent = c.Request.Headers.UserAgent.FirstOrDefault()
        };
        db.Execute("""
            INSERT INTO sessions (id, user_id, token, created_at, updated_at, last_activity_at, expires_at,
                authentication_method, ip, user_agent)
            VALUES (@Id, @UserId, @Token, @CreatedAt, @UpdatedAt, @LastActivityAt, @ExpiresAt,
                @AuthenticationMethod, @Ip, @UserAgent)
            """, session, tx);
        return session;
    }

    private static IResult LoggedIn(HttpContext c, UserInfo user, SessionRow session)
    {
        SetSessionCookie(c, session.Token, session.ExpiresAt);
        return Results.Json(new { user, session = Wire(session) });
    }

    private static async ValueTask<IResult> LoginAsync(HttpContext c)
    {
        RequireLocalMode(c, "Password login is disabled");
        var form = await AccountFormAsync(c);
        if (InvalidAccountForm(form, "password", "username") is { } invalid)
            return invalid;
        var username = form["username"].ToString().Trim();
        var password = form["password"].ToString();
        UserRow? user;
        using (var lookup = Open(c))
            user = lookup.QueryFirstOrDefault<UserRow>($"""
                SELECT id, username, library_mode, password_hash
                FROM users WHERE username = @username AND {ManagedUsers} LIMIT 1
                """, new { username, AuthentikIssuer });
        if (user is null || !await Passwords.VerifyAsync(user.PasswordHash, password, c.RequestAborted))
            throw new ApiError(401, "Invalid username or password");

        // Don't hold a SQLite write lock over Argon2, but recheck before issuing a session.
        using var db = Open(c);
        using var tx = db.BeginTransaction();
        if (!db.ExecuteScalar<bool>($"""
            SELECT EXISTS(SELECT 1 FROM users WHERE id = @Id AND password_hash = @PasswordHash AND {ManagedUsers})
            """, new { user.Id, user.PasswordHash, AuthentikIssuer }, tx))
            throw new ApiError(401, "Invalid username or password");
        var session = CreateSession(c, db, tx, user.Id);
        tx.Commit();
        return LoggedIn(c, new UserInfo(user.Id, user.Username, user.LibraryMode), session);
    }

    private static async ValueTask<IResult> RegisterAsync(HttpContext c)
    {
        RequireLocalMode(c, "Password registration is disabled");
        var form = await AccountFormAsync(c);
        if (InvalidAccountForm(form, "password", "username") is { } invalid)
            return invalid;
        var username = AccountName(form);
        var hash = await NewPasswordHashAsync(c, form["password"].ToString());
        using var db = Open(c);
        using var tx = db.BeginTransaction();
        var user = InsertAccount(c, db, tx, username, hash, 0);
        var session = CreateSession(c, db, tx, user.Id);
        tx.Commit();
        return LoggedIn(c, user, session);
    }

    private static async ValueTask<IResult> ChangePasswordAsync(HttpContext c)
    {
        RequireLocalMode(c, "Password changes are unavailable with external authentication");
        var user = User(c);
        if (c.Items.ContainsKey(ImpersonatorKey))
            throw new ApiError(403, "Forbidden");
        var form = await AccountFormAsync(c);
        if (InvalidAccountForm(form, "new_password", "password") is { } invalid)
            return invalid;
        string? oldHash;
        using (var lookup = Open(c))
            oldHash = lookup.QuerySingleOrDefault<string>($"SELECT password_hash FROM users WHERE id = @Id AND {ManagedUsers}",
                new { user.Id, AuthentikIssuer });
        if (!await Passwords.VerifyAsync(oldHash, form["password"].ToString(), c.RequestAborted))
            throw new ApiError(401, "Invalid current password");
        var hash = await NewPasswordHashAsync(c, form["new_password"].ToString());

        var now = Now();
        var token = SessionToken(c);
        using var db = Open(c);
        using var tx = db.BeginTransaction();
        var changed = db.Execute($"""
            UPDATE users SET password_hash = @hash, updated_at = @now
            WHERE id = @Id AND password_hash = @oldHash AND {ManagedUsers}
              AND EXISTS (SELECT 1 FROM sessions WHERE user_id = @Id AND token = @token
                          AND authentication_method = 'password' AND status = 1 AND expires_at > @now)
            """, new { user.Id, hash, oldHash, now, token, AuthentikIssuer }, tx);
        if (changed != 1)
            throw new ApiError(401, "Invalid current password");
        db.Execute("""
            UPDATE sessions SET status = 0, updated_at = @now
            WHERE user_id = @Id AND status = 1 AND token <> @token
            """, new { user.Id, token, now }, tx);
        tx.Commit();
        return Results.Json(true);
    }
}
