namespace Beacon.Security;

/// <summary>Origin check for state-changing requests that authenticate with the session cookie.</summary>
public static class OriginGuard
{
    private static readonly string[] PublicPaths = ["/u", "/confirm", "/api/submission"];

    public static bool Allows(HttpRequest request, IEnumerable<string> allowedOrigins)
    {
        if (request.Method is not ("POST" or "PUT" or "PATCH" or "DELETE")
            || !request.Cookies.ContainsKey(JwtAuthHandler.CookieName)
            || JwtAuthHandler.BearerValue(request) is not null
            || !string.IsNullOrEmpty(request.Headers[ApiKeyAuthHandler.ApiKeyHeader])
            || PublicPaths.Any(p => request.Path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
            return true;

        var source = request.Headers.Origin.ToString() is { Length: > 0 } origin ? origin : request.Headers.Referer.ToString();
        if (!Uri.TryCreate(source, UriKind.Absolute, out var uri))
            return false;

        var sameOrigin = uri.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == request.Scheme);
        return sameOrigin || allowedOrigins.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparer.OrdinalIgnoreCase);
    }
}
