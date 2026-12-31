using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace EsWe.Tests;

public sealed class ExternalLogins
{
    private static string Challenge(string verifier) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    [Fact]
    public async Task OidcChallengeValidatesStateAndSignedClaimsThenCreatesRevocableLocalSession()
    {
        await using var issuer = new LoopbackProvider();
        using var rsa = RSA.Create(2048);
        var key = new RsaSecurityKey(rsa) { KeyId = "loopback" };
        var publicKey = rsa.ExportParameters(false);
        var nonce = "";
        var challenge = "";
        var code = Guid.NewGuid().ToString("N");
        const string clientId = "arcade-client";
        var secret = Guid.NewGuid().ToString("N");
        issuer.App.MapGet("/.well-known/openid-configuration", () => Results.Json(new
        {
            issuer = issuer.Origin,
            authorization_endpoint = issuer.Origin + "/authorize",
            token_endpoint = issuer.Origin + "/token",
            jwks_uri = issuer.Origin + "/keys",
            id_token_signing_alg_values_supported = new[] { "RS256" },
            response_types_supported = new[] { "code" },
            subject_types_supported = new[] { "public" }
        }));
        issuer.App.MapGet("/keys", () => Results.Json(new
        {
            keys = new[] { new { kty = "RSA", kid = key.KeyId, alg = "RS256", use = "sig",
                n = Base64Url.EncodeToString(publicKey.Modulus!), e = Base64Url.EncodeToString(publicKey.Exponent!) } }
        }));
        issuer.App.MapPost("/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            if (form["code"] != code || form["client_id"] != clientId || form["client_secret"] != secret ||
                form["grant_type"] != "authorization_code" || Challenge(form["code_verifier"].ToString()) != challenge)
                return Results.BadRequest();
            var jwt = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = issuer.Origin,
                Audience = clientId,
                Expires = DateTime.UtcNow.AddMinutes(5),
                SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256),
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = "remote-user",
                    ["nonce"] = nonce,
                    ["preferred_username"] = "Guest",
                    ["roles"] = new[] { "player", "reader" }
                }
            });
            return Results.Json(new { id_token = jwt, token_type = "Bearer", access_token = "fixture-access", expires_in = 300 });
        });
        await issuer.App.StartAsync();
        await using var site = new TestSite(legacy: false) { Prefix = "/games" };
        site.Settings["OIDC_ISSUER"] = issuer.Origin;
        site.Settings["OIDC_CLIENT_ID"] = clientId;
        site.Settings["OIDC_CLIENT_SECRET"] = secret;
        site.Settings["OIDC_REQUIRED_ROLE"] = "player";
        site.Settings["OIDC_SESSION_MAX_AGE"] = "300000";
        await site.StartAsync();
        using var browser = site.Client(null);
        var login = await browser.Page("/login");
        Assert.Equal("oidc", login.Text("formType"));
        Assert.DoesNotContain(secret, login.GetRawText());
        await browser.Error("POST", "auth/login", 403, "Password login is disabled",
            Form(("username", "Guest"), ("password", "unused")));
        await browser.Redirect("login/oidc/callback", "/games/login?error=oidc_invalid_state");
        using var start = await browser.Request("GET", "login/oidc?redirect_to=%2Fgames%2Flibrary%2Fhistory", status: 302);
        var destination = start.Headers.Location!;
        Assert.Equal(issuer.Origin + "/authorize", destination.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(destination.Query);
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal(clientId, query["client_id"].ToString());
        Assert.Equal(new Uri(browser.BaseAddress!, "login/oidc/callback").AbsoluteUri, query["redirect_uri"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        challenge = query["code_challenge"].ToString();
        nonce = query["nonce"].ToString();
        Assert.NotEmpty(challenge);
        Assert.NotEmpty(nonce);
        var state = query["state"].ToString();
        Assert.NotEmpty(state);
        Assert.All(start.Headers.GetValues("Set-Cookie"), cookie =>
        {
            Assert.Contains("path=/games/login/oidc/callback", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        });
        await browser.Redirect($"login/oidc/callback?code={code}&state={Uri.EscapeDataString(state)}", "/games/library/history");
        var profile = await browser.Get("users/current");
        var id = profile.Text("id");
        profile.Is(new { id, username = "Guest", libraryMode = 0 });
        Assert.Equal(id, site.Sql("SELECT user_id FROM oidc_identities WHERE issuer=$issuer AND subject='remote-user'",
            ("$issuer", issuer.Origin)));
        Assert.Equal(300000L, site.Sql("SELECT expires_at-created_at FROM sessions WHERE authentication_method='oidc'"));
        await browser.Redirect("logout", "/games");
        Assert.Equal(0L, site.Sql("SELECT status FROM sessions"));
    }

    [Fact]
    public async Task GoogleLoginExchangesPkceAndUsesTheProviderAccountWithoutCreatingPasswordUsers()
    {
        await using var provider = new LoopbackProvider();
        var challenge = "";
        var code = Guid.NewGuid().ToString("N");
        var apiKey = Guid.NewGuid().ToString("N");
        var access = Guid.NewGuid().ToString("N");
        const string created = "2026-03-08T01:20:00.000Z";
        var signedOut = false;
        provider.App.MapPost("/auth/v1/token", async (HttpRequest request) =>
        {
            var data = await request.ReadFromJsonAsync<JsonElement>();
            if (request.Headers["apikey"] != apiKey || request.Query["grant_type"] != "pkce" ||
                data.Text("auth_code") != code || Challenge(data.Text("code_verifier")) != challenge)
                return Results.BadRequest();
            return Results.Json(new { access_token = access, refresh_token = "local-refresh" });
        });
        provider.App.MapGet("/auth/v1/user", (HttpRequest request) =>
            request.Headers.Authorization == "Bearer " + access && request.Headers["apikey"] == apiKey
                ? Results.Json(new { id = "remote-profile", created_at = created, user_metadata = new { preferred_username = "Cloud" } })
                : Results.Unauthorized());
        provider.App.MapPost("/auth/v1/logout", (HttpRequest request) =>
        {
            signedOut = request.Headers.Authorization == "Bearer " + access;
            return Results.NoContent();
        });
        await provider.App.StartAsync();
        await using var site = new TestSite(legacy: false) { Prefix = "/arcade" };
        site.Settings["SUPABASE_URL"] = provider.Origin;
        site.Settings["SUPABASE_ANON_KEY"] = apiKey;
        site.Settings["MAX_ROM_COUNT"] = "4";
        site.Settings["MAX_ROM_COUNT_2026"] = "1";
        await site.StartAsync();
        using var browser = site.Client(null);
        var login = await browser.Page("/login");
        Assert.Equal("oauth", login.Text("formType"));
        Assert.DoesNotContain(apiKey, login.GetRawText());
        await browser.Redirect("login?code=missing-flow", "/arcade/login?error=oauth_callback_failed");
        using var start = await browser.Request("GET", "login/google?redirect_to=%2Farcade%2Flibrary%2Froms", status: 302);
        var destination = start.Headers.Location!;
        Assert.Equal(provider.Origin + "/auth/v1/authorize", destination.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(destination.Query);
        Assert.Equal("google", query["provider"].ToString());
        var callback = new Uri(query["redirect_to"].ToString());
        Assert.Equal(new Uri(browser.BaseAddress!, "login"), new Uri(callback.GetLeftPart(UriPartial.Path)));
        Assert.Equal("/arcade/library/roms", QueryHelpers.ParseQuery(callback.Query)["redirect_to"].ToString());
        challenge = query["code_challenge"].ToString();
        Assert.NotEmpty(challenge);
        await browser.Redirect($"login?code={code}", "/arcade/library/roms");
        var user = new { id = "remote-profile", username = "Cloud", libraryMode = 0, created_at = created };
        (await browser.Get("users/current")).Is(user);
        (await browser.Page("/library")).GetProperty("currentUser").Is(user);
        Assert.Equal("remote-profile", (await browser.UploadRom()).Text("userId"));
        await browser.Error("POST", "roms", 400, "Adding these ROMs would exceed the maximum allowed ROM count of 1.",
            Upload("Another.nes", [42]));
        Assert.Equal(0L, site.Sql("SELECT count(*) FROM users"));
        await browser.Redirect("logout", "/arcade");
        Assert.True(signedOut);
        await browser.Error("GET", "roms", 400, "Unauthorized");
    }
}
