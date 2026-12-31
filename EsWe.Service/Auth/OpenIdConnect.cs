using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Data.Sqlite;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace EsWe.Service;

internal static partial class Api
{
    private const string OidcCallback = "/login/oidc/callback";
    private const string OidcNoncePrefix = "oidc-nonce.";
    private const string OidcStatePrefix = "oidc-state.";
    private static readonly TimeSpan AuthFlowLifetime = TimeSpan.FromMinutes(10);

    private static Uri ProviderUrl(string value, string setting)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)) ||
            uri.Host == "" || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" ||
            value.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) || ch == '\\'))
            throw new InvalidOperationException($"{setting} must be an absolute HTTPS URL (HTTP allowed on loopback)");
        return uri;
    }

    private static void AddOidc(IServiceCollection services, EsWeOptions settings)
    {
        var issuer = ProviderUrl(settings.OidcIssuer, "OIDC_ISSUER");
        if (settings.OidcRedirectUri != "")
            ProviderUrl(settings.OidcRedirectUri, "OIDC_REDIRECT_URI");
        if (settings.OidcSessionMaxAge > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() - Now())
            throw new InvalidOperationException("OIDC_SESSION_MAX_AGE is too large");

        var callback = AuthPath(settings, OidcCallback);
        services.AddAuthentication()
            .AddCookie("oidc-signin")
            .AddOpenIdConnect(options =>
            {
                options.SignInScheme = "oidc-signin";
                options.Authority = settings.OidcIssuer;
                options.RequireHttpsMetadata = issuer.Scheme == "https";
                options.BackchannelHttpHandler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
                options.ClientId = settings.OidcClientId;
                options.ClientSecret = settings.OidcClientSecret;
                options.CallbackPath = OidcCallback;
                options.RemoteSignOutPath = PathString.Empty;
                options.SignedOutCallbackPath = PathString.Empty;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.UsePkce = true;
                options.MapInboundClaims = false;
                options.ClaimActions.Clear();
                options.TokenValidationParameters.ValidIssuer = settings.OidcIssuer;
                options.TokenValidationParameters.ValidAudience = settings.OidcClientId;
                options.TokenValidationParameters.ValidateIssuerSigningKey = true;
                options.Scope.Clear();
                foreach (var scope in settings.OidcScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    options.Scope.Add(scope);

                options.RemoteAuthenticationTimeout = AuthFlowLifetime;
                options.ProtocolValidator.NonceLifetime = AuthFlowLifetime;
                options.CorrelationCookie.Name = OidcStatePrefix;
                options.NonceCookie.Name = OidcNoncePrefix;
                foreach (var cookie in new[] { options.CorrelationCookie, options.NonceCookie })
                {
                    cookie.Path = callback;
                    cookie.SameSite = SameSiteMode.Lax;
                    cookie.HttpOnly = true;
                    cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                    cookie.MaxAge = AuthFlowLifetime;
                }

                options.Events.OnRedirectToIdentityProvider = context =>
                {
                    context.ProtocolMessage.RedirectUri = settings.OidcRedirectUri != ""
                        ? settings.OidcRedirectUri : PublicAuthOrigin(context.HttpContext) + callback;
                    return Task.CompletedTask;
                };
                options.Events.OnRemoteFailure = context =>
                {
                    OidcFailure(context.HttpContext);
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
                options.Events.OnAuthenticationFailed = context =>
                {
                    OidcFailure(context.HttpContext);
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
                options.Events.OnTicketReceived = FinishOidcLogin;
            });
    }

    private static async ValueTask<IResult> LoginOidcAsync(HttpContext c)
    {
        if (EffectiveAuthMode(c) != "oidc")
            return Results.Redirect(AuthPath(Options(c), "/login"));
        var redirect = SafeAuthRedirect(c, c.Request.Query["redirect_to"]);
        if (Current(c) != null)
            return Results.Redirect(redirect);
        try
        {
            await c.ChallengeAsync(OpenIdConnectDefaults.AuthenticationScheme,
                new AuthenticationProperties { RedirectUri = redirect });
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException)
        {
            OidcFailure(c);
        }
        return Results.Empty;
    }

    private static bool HasOidcState(HttpContext c) =>
        c.Request.Query["state"].Count == 1 && c.Request.Cookies.Keys.Any(k => k.StartsWith(OidcStatePrefix, StringComparison.Ordinal)) &&
        c.Request.Cookies.Keys.Any(k => k.StartsWith(OidcNoncePrefix, StringComparison.Ordinal));

    private static void OidcFailure(HttpContext c, bool missingState = false)
    {
        var path = AuthPath(Options(c), OidcCallback);
        foreach (var key in c.Request.Cookies.Keys)
        {
            if (key.StartsWith(OidcNoncePrefix, StringComparison.Ordinal) || key.StartsWith(OidcStatePrefix, StringComparison.Ordinal))
                c.Response.Cookies.Delete(key, new CookieOptions { Path = path });
        }
        var error = missingState ? "oidc_invalid_state" : "oidc_callback_failed";
        c.Response.Redirect(AuthPath(Options(c), "/login?error=" + error));
    }

    private static string OidcClaim(ClaimsPrincipal principal, string name)
    {
        if (principal.FindAll(name).ToArray() is not [{ ValueType: ClaimValueTypes.String, Value: var value }] ||
            string.IsNullOrWhiteSpace(value))
            throw new ApiError(403, "The OIDC identity is missing a required claim");
        return value;
    }

    private static Task FinishOidcLogin(TicketReceivedContext context)
    {
        // TicketReceived runs after signature, issuer, audience, lifetime, correlation and nonce validation.
        // Use the application's revocable database session instead of issuing a second ASP.NET login cookie.
        context.HandleResponse();
        var c = context.HttpContext;
        try
        {
            var principal = context.Principal ?? throw new ApiError(403, "Missing OIDC identity");
            var issuer = OidcClaim(principal, "iss");
            var subject = OidcClaim(principal, "sub");
            var username = OidcClaim(principal, "preferred_username").Trim();
            var settings = Options(c);
            if (issuer != settings.OidcIssuer || issuer == AuthentikIssuer)
                throw new ApiError(403, "Unexpected identity issuer");
            var required = settings.OidcRequiredRole.Trim();
            if (required != "")
            {
                var roles = principal.FindAll("roles").ToArray();
                if (roles.Any(r => r.ValueType != ClaimValueTypes.String) || !roles.Any(r => r.Value == required))
                    throw new ApiError(403, "The OIDC identity does not have the required role");
            }

            using var db = Open(c);
            using var tx = db.BeginTransaction();
            var id = OidcAccount(c, db, tx, issuer, subject, username);
            var session = CreateSession(c, db, tx, id);
            tx.Commit();
            SetSessionCookie(c, session.Token, session.ExpiresAt);
            c.Response.Redirect(SafeAuthRedirect(c, context.ReturnUri));
        }
        catch (ApiError)
        {
            OidcFailure(c);
        }
        return Task.CompletedTask;
    }

    private static string OidcAccount(HttpContext c, SqliteConnection db, SqliteTransaction tx,
        string issuer, string subject, string username)
    {
        var linked = LinkedAccount(db, issuer, subject, tx);
        if (linked != null)
            return linked.Id;

        // Preserve first-login binding of an existing local or pre-provisioned, unlinked username.
        var id = db.QueryFirstOrDefault<string>("SELECT id FROM users WHERE status = 1 AND username = @username LIMIT 1",
            new { username }, tx);
        if (id == null)
            id = InsertAccount(c, db, tx, username, null, 0).Id;
        else if (db.ExecuteScalar<bool>("SELECT EXISTS(SELECT 1 FROM oidc_identities WHERE user_id = @id)", new { id }, tx))
            throw new ApiError(409, "This username belongs to another OIDC identity");

        LinkIdentity(db, tx, id, issuer, subject);
        return id;
    }
}
