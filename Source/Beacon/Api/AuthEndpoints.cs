using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using Beacon.Core.Models;
using Beacon.Core.Security;
using Beacon.Core.Services;
using Beacon.Security;
using Microsoft.Extensions.Options;
using Beacon.Storage;

namespace Beacon.Api;

public static class AuthEndpoints
{
    private const int MaxUsernameLength = 256;
    internal const int MaxPasswordLength = 1024;

    public static void MapAuthEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/api/admin/auth", Login)
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/auth/refresh", Refresh)
            .RequireAuthorization()
            .ExcludeFromDescription();

        // No auth required, always safe to clear the cookie
        routes.MapPost("/api/admin/auth/logout", Logout)
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/auth/me", Me)
            .RequireAuthorization()
            .ExcludeFromDescription();
    }

    internal static async Task<IResult> Login(
        LoginRequest request,
        HttpContext httpContext,
        IWebHostEnvironment env,
        IOptionsMonitor<ApiKeyAuthOptions> apiKeyOptions,
        IOptionsMonitor<JwtAuthOptions> jwtOptions,
        LoginLockout lockout,
        ISystemConfigurationService configService,
        UserRepository? userRepo = null)
    {
        var opts = apiKeyOptions.Get(ApiKeyAuthExtensions.SchemeName);
        var userAuthentication = opts.UserAuthentication ?? "";
        var signingKey = jwtOptions.Get(JwtAuthExtensions.SchemeName).SigningKey;
        var expiresAt = DateTimeOffset.UtcNow + JwtAuthHandler.SessionSlide(request.Remember);

        request = request with { Username = request.Username?.Trim() };
        if (request.Username is { Length: > MaxUsernameLength } || request.Password is { Length: > MaxPasswordLength })
            return Results.Json(new { error = "Invalid credentials." }, statusCode: 401);

        // Key on the account when one is named, otherwise on the caller: an API-key login has no subject.
        var ipKey = $"ip:{SubmissionRateLimiter.GetClientIp(httpContext)}";
        var lockKey = !string.IsNullOrEmpty(request.Username) && userAuthentication is "user" or "both"
            ? $"user:{request.Username}"
            : ipKey;
        var keyOffered = userAuthentication == "both" && !string.IsNullOrEmpty(request.ApiKey) && !configService.Get().RequireUserSignIn;

        // `accounts unlock` and other account changes set UpdatedAt: a lock older than that is released.
        var accountLocked = lockout.IsLocked(lockKey, out var retryAfter)
            && (userRepo is null || string.IsNullOrEmpty(request.Username)
                || lockout.IsLocked(lockKey, out retryAfter, (await userRepo.FindByUsernameAsync(request.Username))?.UpdatedAt));
        if (keyOffered ? lockout.IsLocked(ipKey, out retryAfter) : accountLocked)
        {
            httpContext.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString();
            return Results.Json(
                new { error = "Too many failed attempts. Try again later." }, statusCode: 429);
        }

        IResult Denied(string error = "Invalid credentials.", int statusCode = 401)
        {
            lockout.RecordFailure(lockKey);
            return Results.Json(new { error }, statusCode: statusCode);
        }

        IResult Granted(string subject, string role, bool adminKey = false, bool keyLogin = false)
        {
            lockout.Reset(adminKey || keyLogin ? ipKey : lockKey);
            return OkWithCookie(httpContext, env, signingKey, subject, expiresAt, role, adminKey, keyLogin: keyLogin, remember: request.Remember);
        }

        if (configService.Get().RequireUserSignIn && userAuthentication is "user" or "both")
        {
            if (string.IsNullOrEmpty(request.Username))
                return Denied("Sign in with a username and password.", 403);
            request = request with { ApiKey = null };
        }

        if (userAuthentication == "user")
        {
            if (string.IsNullOrEmpty(request.Username) || string.IsNullOrEmpty(request.Password))
                return Denied();

            if (userRepo == null)
                return Results.Json(new { error = "User authentication not configured." }, statusCode: 500);

            var user = await userRepo.FindByUsernameAsync(request.Username);
            if (!VerifyPassword(user, request.Password))
                return Denied();

            await userRepo.SetLastLoginAsync(user.Id);
            return Granted(user.Username, user.Role);
        }

        if (userAuthentication == "api")
        {
            if (string.IsNullOrEmpty(request.ApiKey))
                return Denied();

            var adminApiKey = opts.AdminApiKey ?? "";
            if (!string.IsNullOrEmpty(adminApiKey) && ApiKeyGenerator.SecretEquals(request.ApiKey, adminApiKey))
                return Granted("admin", "admin", adminKey: true);

            if (userRepo != null)
            {
                var keyHash = ApiKeyGenerator.ComputeHash(request.ApiKey);
                var user = await userRepo.FindByApiKeyHashAsync(keyHash);
                if (user != null && user.IsEnabled)
                {
                    await userRepo.SetLastLoginAsync(user.Id);
                    return Granted(user.Username, user.Role, keyLogin: true);
                }
            }

            return Denied();
        }

        if (userAuthentication == "both")
        {
            if (userRepo == null)
                return Results.Json(new { error = "User authentication not configured." }, statusCode: 500);

            if (!accountLocked && !string.IsNullOrEmpty(request.Username) && !string.IsNullOrEmpty(request.Password))
            {
                var user = await userRepo.FindByUsernameAsync(request.Username);
                if (VerifyPassword(user, request.Password))
                {
                    await userRepo.SetLastLoginAsync(user.Id);
                    return Granted(user.Username, user.Role);
                }
                if (keyOffered)
                    lockout.RecordFailure(lockKey);
            }

            if (!string.IsNullOrEmpty(request.ApiKey))
            {
                var adminApiKey = opts.AdminApiKey ?? "";
                if (!string.IsNullOrEmpty(adminApiKey) && ApiKeyGenerator.SecretEquals(request.ApiKey, adminApiKey))
                    return Granted("admin", "admin", adminKey: true);

                var keyHash = ApiKeyGenerator.ComputeHash(request.ApiKey);
                var userByKey = await userRepo.FindByApiKeyHashAsync(keyHash);
                if (userByKey != null && userByKey.IsEnabled)
                {
                    await userRepo.SetLastLoginAsync(userByKey.Id);
                    return Granted(userByKey.Username, userByKey.Role, keyLogin: true);
                }

                lockKey = ipKey;
            }

            return Denied();
        }

        // Legacy mode: global AdminApiKey only
        if (string.IsNullOrEmpty(request.ApiKey))
            return Denied("API key is required.", 400);

        var legacyAdminKey = opts.AdminApiKey ?? "";
        if (!ApiKeyGenerator.SecretEquals(request.ApiKey, legacyAdminKey))
            return Denied("Invalid API key.");

        return Granted("admin", "admin", adminKey: true);
    }

    private static readonly (string Hash, string Salt) DummyPassword = PasswordHasher.HashPassword(Guid.NewGuid().ToString());

    // Unknown and disabled accounts run the same hash: response time must not reveal which usernames exist.
    private static bool VerifyPassword([NotNullWhen(true)] User? user, string password)
    {
        var valid = PasswordHasher.VerifyPassword(password, user?.PasswordHash ?? DummyPassword.Hash, user?.Salt ?? DummyPassword.Salt);
        return valid && user is { IsEnabled: true };
    }

    internal static async Task<IResult> Refresh(
        HttpContext httpContext,
        IWebHostEnvironment env,
        IOptionsMonitor<JwtAuthOptions> jwtOptions,
        TokenUsageRepository tokenUsage)
    {
        // Only a cookie session can be extended; an API-key principal has no session to refresh.
        if (httpContext.User.Identity?.AuthenticationType != JwtAuthExtensions.SchemeName)
            return Results.Forbid();

        var signingKey = jwtOptions.Get(JwtAuthExtensions.SchemeName).SigningKey;
        var sub = httpContext.User.FindFirstValue(ClaimTypes.Name) ?? "admin";
        var role = httpContext.User.FindFirstValue(ClaimTypes.Role) ?? "admin";
        var adminKey = httpContext.User.HasClaim(JwtAuthHandler.AdminKeyClaim, "true");
        var keyLogin = httpContext.User.HasClaim(JwtAuthHandler.KeyLoginClaim, "true");
        var remember = httpContext.User.HasClaim(JwtAuthHandler.RememberClaim, "true");
        if (!long.TryParse(httpContext.User.FindFirstValue(JwtAuthHandler.AuthTimeClaim), out var authSeconds))
            return Results.Unauthorized();
        var authTime = DateTimeOffset.FromUnixTimeSeconds(authSeconds);
        if (JwtAuthHandler.RefreshedExpiry(authTime, DateTimeOffset.UtcNow, JwtAuthHandler.SessionSlide(remember), remember) is not { } expiresAt)
            return Results.Unauthorized();
        // One live token per session: a concurrent refresh that lost the revocation claim gets no replacement.
        if (!await JwtAuthHandler.RevokeAsync(tokenUsage, signingKey, JwtAuthHandler.ReadToken(httpContext.Request)))
            return Results.Conflict();
        return OkWithCookie(httpContext, env, signingKey, sub, expiresAt, role, adminKey, authTime, keyLogin, remember);
    }

    private static async Task<IResult> Logout(HttpContext httpContext)
    {
        await EndSessionAsync(httpContext);
        return Results.NoContent();
    }

    internal static async Task EndSessionAsync(HttpContext httpContext)
    {
        var tokenUsage = httpContext.RequestServices.GetRequiredService<TokenUsageRepository>();
        var jwtOptions = httpContext.RequestServices.GetRequiredService<IOptionsMonitor<JwtAuthOptions>>();
        await JwtAuthHandler.RevokeAsync(tokenUsage, jwtOptions.Get(JwtAuthExtensions.SchemeName).SigningKey, JwtAuthHandler.ReadToken(httpContext.Request));

        // Expire the auth cookie
        httpContext.Response.Cookies.Append(JwtAuthHandler.CookieName, "", new CookieOptions
        {
            HttpOnly = true,
            Secure = !httpContext.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment(),
            SameSite = SameSiteMode.Lax,
            Path = "/",
            Expires = DateTimeOffset.UnixEpoch
        });
    }

    private static IResult Me(HttpContext httpContext, IOptionsMonitor<JwtAuthOptions> jwtOptions)
    {
        var sub = httpContext.User.FindFirstValue(ClaimTypes.Name) ?? "admin";
        var role = httpContext.User.FindFirstValue(ClaimTypes.Role) ?? "admin";

        DateTimeOffset? expiresAt = null;
        if (httpContext.Request.Cookies.TryGetValue(JwtAuthHandler.CookieName, out var token))
        {
            var key = jwtOptions.Get(JwtAuthExtensions.SchemeName).SigningKey;
            JwtAuthHandler.TryValidateToken(key, token, out _, out _, out expiresAt);
        }

        return Results.Ok(new { role, username = sub, expiresAt = expiresAt?.ToString("o") });
    }

    // Sets the HttpOnly auth cookie and returns {role, username, expiresAt}
    private static IResult OkWithCookie(
        HttpContext httpContext,
        IWebHostEnvironment env,
        byte[] signingKey,
        string subject,
        DateTimeOffset expiresAt,
        string role,
        bool adminKey = false,
        DateTimeOffset? authTime = null,
        bool keyLogin = false,
        bool remember = false)
    {
        AppendSessionCookie(httpContext, env, signingKey, subject, expiresAt, role, adminKey, authTime, keyLogin, remember);
        return Results.Ok(new { role, username = subject, expiresAt = expiresAt.ToString("o") });
    }

    /// <summary>Reissues the caller's own session cookie after an account change that ends every earlier session.</summary>
    internal static void RenewSession(HttpContext httpContext, string username, string role)
    {
        var user = httpContext.User;
        if (!user.HasClaim(c => c.Type == JwtAuthHandler.AuthTimeClaim) || user.HasClaim(JwtAuthHandler.AdminKeyClaim, "true"))
            return;

        var services = httpContext.RequestServices;
        var remember = user.HasClaim(JwtAuthHandler.RememberClaim, "true");
        AppendSessionCookie(httpContext, services.GetRequiredService<IWebHostEnvironment>(),
            services.GetRequiredService<IOptionsMonitor<JwtAuthOptions>>().Get(JwtAuthExtensions.SchemeName).SigningKey,
            username, DateTimeOffset.UtcNow + JwtAuthHandler.SessionSlide(remember), role,
            keyLogin: user.HasClaim(JwtAuthHandler.KeyLoginClaim, "true"), remember: remember);
    }

    internal static void AppendSessionCookie(
        HttpContext httpContext,
        IWebHostEnvironment env,
        byte[] signingKey,
        string subject,
        DateTimeOffset expiresAt,
        string role,
        bool adminKey = false,
        DateTimeOffset? authTime = null,
        bool keyLogin = false,
        bool remember = false)
    {
        var token = JwtAuthHandler.CreateToken(signingKey, subject, expiresAt, role, adminKey, authTime, keyLogin, remember);
        httpContext.Response.Cookies.Append(JwtAuthHandler.CookieName, token, new CookieOptions
        {
            HttpOnly = true,
            Secure = !env.IsDevelopment(),     // HTTPS-only in production
            SameSite = SameSiteMode.Lax,         // CSRF protection; works same-site (incl. different ports on localhost)
            Path = "/",
            Expires = remember ? expiresAt : null
        });
    }

    internal sealed record LoginRequest(string? ApiKey = null, string? Username = null, string? Password = null, bool Remember = false);
}
