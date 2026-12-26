using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Beacon.Core.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Beacon.Storage;

namespace Beacon.Security;

public class JwtAuthHandler : AuthenticationHandler<JwtAuthOptions>
{
    private readonly UserRepository? _userRepository;
    private readonly TokenUsageRepository? _tokenUsage;
    private readonly ISystemConfigurationService? _configService;

    public JwtAuthHandler(
        IOptionsMonitor<JwtAuthOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        UserRepository? userRepository = null,
        TokenUsageRepository? tokenUsage = null,
        ISystemConfigurationService? configService = null) : base(options, logger, encoder)
    {
        _userRepository = userRepository;
        _tokenUsage = tokenUsage;
        _configService = configService;
    }

    /// <summary>Key under which a signed-out session token is stored in UsedTokens (64 hex characters, the column limit).</summary>
    public static string SessionHash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    /// <summary>Revokes a valid session token until its expiry. Returns false if the token is invalid or already revoked.</summary>
    public static async Task<bool> RevokeAsync(TokenUsageRepository tokenUsage, byte[] signingKey, string? token)
    {
        if (string.IsNullOrEmpty(token) || !TryValidateToken(signingKey, token, out _, out _, out var expiresAt) || expiresAt is null)
            return false;
        return await tokenUsage.TryMarkUsedAsync(SessionHash(token), expiresAt.Value.UtcDateTime);
    }

    public static string CookieName { get; private set; } = "beacon_auth";

    public static string InstanceCookieName(byte[] signingKey, bool secure)
    {
        var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData([.. "beacon-auth-cookie"u8, .. signingKey]))[..12].ToLowerInvariant();
        return (secure ? "__Host-" : "") + "beacon_auth_" + id;
    }

    public static void UseInstanceCookieName(byte[] signingKey, bool secure) =>
        CookieName = InstanceCookieName(signingKey, secure);

    /// <summary>Session token from the Bearer header, else from the auth cookie.</summary>
    internal static string? ReadToken(HttpRequest request)
    {
        var bearer = BearerValue(request);
        if (bearer is not null && IsSessionToken(bearer)) return bearer;
        return request.Cookies.TryGetValue(CookieName, out var cookie) ? cookie : null;
    }

    /// <summary>Value of an <c>Authorization: Bearer</c> header, or null.</summary>
    internal static string? BearerValue(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        var value = header["Bearer ".Length..].Trim();
        return value.Length > 0 ? value : null;
    }

    // Session tokens are JWTs (header.payload.signature); API keys are base64 and never contain a dot
    internal static bool IsSessionToken(string bearer) => bearer.Count(c => c == '.') == 2;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var token = ReadToken(Request);

        if (string.IsNullOrEmpty(token))
            return AuthenticateResult.NoResult();

        try
        {
            var payloadResult = ValidateToken(token, Options.SigningKey);
            if (payloadResult == null)
                return AuthenticateResult.Fail("Invalid token signature");

            var payload = payloadResult.Value;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            if (payload.TryGetProperty("nbf", out var nbfElement))
            {
                if (now < nbfElement.GetInt64())
                    return AuthenticateResult.Fail("Token not yet valid");
            }

            if (payload.TryGetProperty("exp", out var expElement))
            {
                if (now >= expElement.GetInt64())
                    return AuthenticateResult.Fail("Token expired");
            }
            else
            {
                return AuthenticateResult.Fail("Token missing expiry");
            }

            // JWTs are stateless: logout stores the token as revoked.
            if (_tokenUsage != null && await _tokenUsage.IsTokenUsedAsync(SessionHash(token)))
                return AuthenticateResult.Fail("Session ended");

            var sub = payload.TryGetProperty("sub", out var subElement) ? subElement.GetString() : null;
            if (string.IsNullOrEmpty(sub))
                return AuthenticateResult.Fail("Token missing subject");

            if (!payload.TryGetProperty("role", out var roleElement))
                return AuthenticateResult.Fail("Token missing role claim");

            var role = roleElement.GetString();
            if (string.IsNullOrEmpty(role))
                return AuthenticateResult.Fail("Token missing role claim");

            var isAdminKey = payload.TryGetProperty("akey", out var akeyElement) && akeyElement.ValueKind == JsonValueKind.True;
            var isKeyLogin = isAdminKey || (payload.TryGetProperty("kl", out var klElement) && klElement.ValueKind == JsonValueKind.True);
            if (isKeyLogin && Options.UserAuthentication is "user" or "both" && _configService?.Get().RequireUserSignIn == true)
                return AuthenticateResult.Fail("API key sessions are disabled");

            // Tokens issued before auth_time existed fall back to iat.
            if (!payload.TryGetProperty("auth_time", out var authTimeElement) && !payload.TryGetProperty("iat", out authTimeElement))
                return AuthenticateResult.Fail("Token missing issue time");
            var authTime = authTimeElement.GetInt64();

            // Per-user tokens are checked against the database so deletion, disabling and role changes apply immediately.
            if (!isAdminKey && !string.IsNullOrEmpty(Options.UserAuthentication) && _userRepository != null)
            {
                var user = await _userRepository.FindByUsernameAsync(sub);
                if (user == null)
                    return AuthenticateResult.Fail("User not found");
                if (!user.IsEnabled)
                    return AuthenticateResult.Fail("User is disabled");
                if (user.UpdatedAt is { } updatedAt && new DateTimeOffset(DateTime.SpecifyKind(updatedAt, DateTimeKind.Utc)).ToUnixTimeSeconds() > authTime)
                    return AuthenticateResult.Fail("Account changed after sign-in");
                role = user.Role;
            }

            List<Claim> claims =
            [
                new(ClaimTypes.Name, sub),
                new(ClaimTypes.Role, role),
                new(AuthTimeClaim, authTime.ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64)
            ];
            if (isAdminKey)
                claims.Add(new Claim(AdminKeyClaim, "true"));
            if (isKeyLogin)
                claims.Add(new Claim(KeyLoginClaim, "true"));
            if (payload.TryGetProperty("rem", out var remElement) && remElement.ValueKind == JsonValueKind.True)
                claims.Add(new Claim(RememberClaim, "true"));
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, Scheme.Name);

            return AuthenticateResult.Success(ticket);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "JWT validation failed");
            return AuthenticateResult.Fail("Invalid token");
        }
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 401;
        Response.Headers.WWWAuthenticate = "Bearer";
        await Response.WriteAsJsonAsync(Beacon.Api.ApiError.ForStatus(StatusCodes.Status401Unauthorized));
        await Response.CompleteAsync();
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = 403;
        await Response.WriteAsJsonAsync(Beacon.Api.ApiError.ForStatus(StatusCodes.Status403Forbidden));
        await Response.CompleteAsync();
    }

    /// <summary>
    /// Validates signature and expiry without DB lookups. Used for lightweight page-serve checks.
    /// </summary>
    public static bool TryValidateToken(byte[] signingKey, string token,
        out string? subject, out string? role, out DateTimeOffset? expiresAt)
    {
        subject = null; role = null; expiresAt = null;
        try
        {
            var payload = ValidateToken(token, signingKey);
            if (payload == null) return false;

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!payload.Value.TryGetProperty("exp", out var expEl)) return false;
            var expSeconds = expEl.GetInt64();
            if (now >= expSeconds) return false;
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(expSeconds);

            subject = payload.Value.TryGetProperty("sub", out var subEl) ? subEl.GetString() : null;
            role = payload.Value.TryGetProperty("role", out var roleEl) ? roleEl.GetString() : null;
            return !string.IsNullOrEmpty(subject);
        }
        catch { return false; }
    }

    private static JsonElement? ValidateToken(string token, byte[] signingKey)
    {
        var parts = token.Split('.');
        if (parts.Length != 3)
            return null;

        var signatureInput = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        using var hmac = new HMACSHA256(signingKey);
        var computedSignature = hmac.ComputeHash(signatureInput);
        var expectedSignature = Base64Url.DecodeFromChars(parts[2]);

        if (!CryptographicOperations.FixedTimeEquals(computedSignature, expectedSignature))
            return null;

        var payloadJson = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[1]));
        return JsonSerializer.Deserialize<JsonElement>(payloadJson);
    }

    /// <summary>Marks a session issued for the global AdminApiKey, which has no user record.</summary>
    public const string AdminKeyClaim = "beacon:akey";
    public const string KeyLoginClaim = "beacon:kl";

    /// <summary>Unix time of the sign-in that started the session; refresh keeps it unchanged.</summary>
    public const string AuthTimeClaim = "beacon:auth_time";

    public const string RememberClaim = "beacon:remember";

    /// <summary>Absolute session lifetime from sign-in; refresh never extends a session past it.</summary>
    public static readonly TimeSpan MaxSessionLifetime = TimeSpan.FromHours(8);

    public static readonly TimeSpan RememberedSessionLifetime = TimeSpan.FromDays(30);

    public static TimeSpan SessionSlide(bool remember) => remember ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);

    /// <summary>Expiry for a refreshed session, or null when the session has reached <see cref="MaxSessionLifetime"/>.</summary>
    public static DateTimeOffset? RefreshedExpiry(DateTimeOffset authTime, DateTimeOffset now, TimeSpan slide, bool remember = false)
    {
        var cap = authTime + (remember ? RememberedSessionLifetime : MaxSessionLifetime);
        return now >= cap ? null : (now + slide < cap ? now + slide : cap);
    }

    public static string CreateToken(byte[] signingKey, string subject, DateTimeOffset expiresAt, string role = "admin", bool adminKey = false, DateTimeOffset? authTime = null, bool keyLogin = false, bool remember = false)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Base64Url.EncodeToString("""{"alg":"HS256","typ":"JWT"}"""u8);

        // Serialize, never interpolate: an unescaped quote in the subject would inject payload claims.
        var payload = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new
        {
            sub = subject,
            role,
            akey = adminKey,
            kl = keyLogin || adminKey,
            rem = remember,
            iat = now,
            auth_time = authTime?.ToUnixTimeSeconds() ?? now,
            exp = expiresAt.ToUnixTimeSeconds(),
            // Unique per token: revocation is keyed by token hash, and a same-second refresh reissues identical claims.
            jti = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16))
        }));

        var signatureInput = Encoding.ASCII.GetBytes($"{header}.{payload}");
        using var hmac = new HMACSHA256(signingKey);
        var signature = Base64Url.EncodeToString(hmac.ComputeHash(signatureInput));

        return $"{header}.{payload}.{signature}";
    }
}

public class JwtAuthOptions : AuthenticationSchemeOptions
{
    public byte[] SigningKey { get; set; } = [];
    public string UserAuthentication { get; set; } = "";
}

public static class JwtAuthExtensions
{
    public const string SchemeName = "Jwt";

    /// <summary>X-Api-Key, else an API key as Bearer, to the API key handler; a session JWT (Bearer or cookie) to the JWT handler.</summary>
    public static string SelectScheme(HttpContext context)
    {
        if (!string.IsNullOrEmpty(context.Request.Headers[ApiKeyAuthHandler.ApiKeyHeader]))
            return ApiKeyAuthExtensions.SchemeName;
        var bearer = JwtAuthHandler.BearerValue(context.Request);
        if (bearer is not null)
            return JwtAuthHandler.IsSessionToken(bearer) ? SchemeName : ApiKeyAuthExtensions.SchemeName;
        return context.Request.Cookies.ContainsKey(JwtAuthHandler.CookieName) ? SchemeName : ApiKeyAuthExtensions.SchemeName;
    }

    public static AuthenticationBuilder AddJwtAuth(
        this AuthenticationBuilder builder,
        Action<JwtAuthOptions> configureOptions)
    {
        return builder.AddScheme<JwtAuthOptions, JwtAuthHandler>(
            SchemeName, configureOptions);
    }
}
