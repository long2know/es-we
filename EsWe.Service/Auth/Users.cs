using Dapper;
using Microsoft.Data.Sqlite;

namespace EsWe.Service;

internal static partial class Api
{
    private const string ManagedUsers = """
        users.status = 1 AND NOT EXISTS (
            SELECT 1 FROM oidc_identities i WHERE i.user_id = users.id AND i.issuer = @AuthentikIssuer
        )
        """;

    private static void RequireManagedMode(HttpContext c)
    {
        if (EffectiveAuthMode(c) == "authentik")
            throw new ApiError(403, "Accounts are managed by the identity provider");
    }

    private static void RequireLocalMode(HttpContext c, string message)
    {
        RequireManagedMode(c);
        if (EffectiveAuthMode(c) != "local")
            throw new ApiError(403, message);
    }

    private static UserInfo RequireAccountOwner(HttpContext c)
    {
        RequireManagedMode(c);
        if (EffectiveAuthMode(c) == "supabase" || c.Items.ContainsKey(ImpersonatorKey) || !IsAdmin(c))
            throw new ApiError(403, "Forbidden");
        return User(c);
    }

    private static async Task<IFormCollection> AccountFormAsync(HttpContext c)
    {
        if (!c.Request.HasFormContentType)
            return FormCollection.Empty;
        return await c.Request.ReadFormAsync(c.RequestAborted);
    }

    private static IResult? InvalidAccountForm(IFormCollection form, params string[] fields)
    {
        var issues = new List<object>();
        foreach (var field in fields)
        {
            var values = form[field];
            var expected = field == "libraryMode" ? "number" : "string";
            var received = values.Count switch
            {
                0 => "undefined",
                > 1 => "array",
                _ => field == "libraryMode" && values[0]?.Trim() is not ("" or "0" or "1") ? "invalid number" : null
            };
            if (received != null)
                issues.Add(new
                {
                    expected,
                    code = "invalid_type",
                    path = new[] { field },
                    message = $"Invalid input: expected {expected}, received {received}"
                });
        }
        return issues.Count == 0 ? null : InvalidFields(issues);
    }

    private static string AccountName(IFormCollection form)
    {
        var username = form["username"].ToString().Trim();
        return username == "" ? throw new ApiError(400, "Username is required") : username;
    }

    private static Task<string> NewPasswordHashAsync(HttpContext c, string password) =>
        password == "" ? throw new ApiError(400, "Password is required") : Passwords.HashAsync(password, c.RequestAborted);

    private static UserInfo InsertAccount(HttpContext c, SqliteConnection db, SqliteTransaction tx,
        string username, string? hash, int libraryMode)
    {
        if (db.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM users WHERE status = 1 AND username = @username)",
            new { username }, tx))
            throw new ApiError(409, "Username already exists");

        var id = Id();
        db.Execute("""
            INSERT INTO users (id, username, library_mode, password_hash, registration_ip, registration_user_agent,
                created_at, updated_at)
            VALUES (@id, @username, @libraryMode, @hash, @ip, @agent, @now, @now)
            """, new
        {
            id,
            username,
            libraryMode,
            hash,
            now = Now(),
            ip = c.Connection.RemoteIpAddress?.ToString(),
            agent = c.Request.Headers.UserAgent.FirstOrDefault()
        }, tx);
        return new UserInfo(id, username, libraryMode);
    }

    private static IResult ListUsers(HttpContext c)
    {
        var owner = RequireAccountOwner(c);
        using var db = Open(c);
        var accounts = db.Query($"""
            SELECT users.id, users.username, users.library_mode, users.created_at,
                   max(s.last_activity_at) AS last_activity_at, users.id = @owner AS is_super
            FROM users LEFT JOIN sessions s ON s.user_id = users.id
            WHERE {ManagedUsers}
            GROUP BY users.id ORDER BY users.created_at, users.rowid
            """, new { owner = owner.Id, AuthentikIssuer });
        return Results.Json(accounts.Select(Wire).ToArray());
    }

    private static async ValueTask<IResult> AddUserAsync(HttpContext c)
    {
        if (EffectiveAuthMode(c) == "supabase")
            throw new ApiError(403, "Local user creation is unavailable");
        RequireAccountOwner(c);
        var form = await AccountFormAsync(c);
        var fields = new List<string> { "username" };
        if (form.ContainsKey("libraryMode"))
            fields.Add("libraryMode");
        if (form.ContainsKey("password"))
            fields.Add("password");
        if (InvalidAccountForm(form, [.. fields]) is { } invalid)
            return invalid;
        var username = AccountName(form);
        var libraryMode = form["libraryMode"].ToString().Trim() == "1" ? 1 : 0;
        var password = form["password"].ToString();
        string? hash = null;
        if (EffectiveAuthMode(c) == "local")
            hash = await NewPasswordHashAsync(c, password);
        else if (password != "")
            throw new ApiError(400, "Passwords are unavailable with OIDC authentication");

        using var db = Open(c);
        using var tx = db.BeginTransaction();
        var user = InsertAccount(c, db, tx, username, hash, libraryMode);
        tx.Commit();
        return Results.Json(user);
    }

    private static async ValueTask<IResult> UpdateUserAsync(HttpContext c, string id)
    {
        var owner = RequireAccountOwner(c);
        var form = await AccountFormAsync(c);
        if (InvalidAccountForm(form, "libraryMode") is { } invalid)
            return invalid;
        if (id == owner.Id)
            throw new ApiError(400, "Cannot modify super user");
        var libraryMode = form["libraryMode"].ToString().Trim() == "1" ? 1 : 0;
        using var db = Open(c);
        var user = db.QuerySingleOrDefault<UserRow>($"""
            UPDATE users SET library_mode = @libraryMode, updated_at = @now
            WHERE id = @id AND {ManagedUsers}
            RETURNING id, username, library_mode
            """, new { id, libraryMode, now = Now(), AuthentikIssuer })
            ?? throw new ApiError(404, "User not found");
        return Results.Json(new UserInfo(user.Id, user.Username, user.LibraryMode));
    }

    private static IResult DeleteUser(HttpContext c, string id)
    {
        if (RequireAccountOwner(c).Id == id)
            throw new ApiError(400, "Cannot delete yourself");
        using var db = Open(c);
        using var tx = db.BeginTransaction();
        var now = Now();
        if (db.Execute($"UPDATE users SET status = 0, updated_at = @now WHERE id = @id AND {ManagedUsers}",
            new { id, now, AuthentikIssuer }, tx) != 1)
            throw new ApiError(404, "User not found");
        db.Execute("UPDATE sessions SET status = 0, updated_at = @now WHERE user_id = @id AND status = 1",
            new { id, now }, tx);
        tx.Commit();
        return Results.Json(new { success = true });
    }

    private static UserRow? LinkedAccount(SqliteConnection db, string issuer, string subject, SqliteTransaction? tx = null)
    {
        var user = db.QuerySingleOrDefault<UserRow>("""
            SELECT i.user_id AS id, u.username, u.library_mode, (i.status = 1 AND coalesce(u.status, 0) = 1) AS status
            FROM oidc_identities i LEFT JOIN users u ON u.id = i.user_id
            WHERE i.issuer = @issuer AND i.subject = @subject
            """, new { issuer, subject }, tx);
        if (user != null && user.Status != 1)
            throw new ApiError(403, "This account is no longer active");
        return user;
    }

    private static void LinkIdentity(SqliteConnection db, SqliteTransaction tx, string userId, string issuer, string subject)
    {
        db.Execute("""
            INSERT INTO oidc_identities (id, user_id, issuer, subject, created_at, updated_at)
            VALUES (@id, @userId, @issuer, @subject, @now, @now)
            """, new { id = Id(), userId, issuer, subject, now = Now() }, tx);
    }
}
