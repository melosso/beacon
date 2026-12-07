using System.Collections.Frozen;
using System.Net;

namespace Beacon.Middleware;

/// <summary>Branded HTML error page. The text is fixed per status and contains no request value.</summary>
public static class ErrorPage
{
    private sealed record Copy(string Title, string Message, string Hint);

    private static readonly FrozenDictionary<int, Copy> Pages = new Dictionary<int, Copy>
    {
        [400] = new("Bad request", "The server cannot process this request.", "Check the address and retry."),
        [404] = new("Not found", "No page exists at this address.", "Check the address."),
        [413] = new("Request too large", "The request exceeds the size limit.", "Send a smaller request."),
        [429] = new("Too many requests", "Too many requests came from this address.", "Wait a minute and retry."),
        [500] = new("Server error", "The server failed to complete the request.", "Retry later. If the error repeats, send the code below to the administrator."),
        [503] = new("Unavailable", "The service is temporarily unavailable.", "Retry later."),
    }.ToFrozenDictionary();

    // Same-origin CSS, fonts, icons, theme.js and status.js are the page's only resources.
    private const string Csp = "default-src 'none'; script-src 'self'; style-src 'self'; font-src 'self'; img-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";

    /// <summary>Returns the displayed status. Access and routing failures return 404 to prevent resource enumeration.</summary>
    public static int Mask(int status) => status switch
    {
        401 or 403 or 404 or 405 or 410 or 421 => StatusCodes.Status404NotFound,
        _ when Pages.ContainsKey(status) => status,
        >= 500 => StatusCodes.Status500InternalServerError,
        _ => StatusCodes.Status400BadRequest,
    };

    /// <summary>Writes the page for <paramref name="status"/> after <see cref="Mask"/>.</summary>
    public static Task WriteAsync(HttpContext context, int status)
    {
        var shown = Mask(status);
        var response = context.Response;
        response.StatusCode = shown;
        // The Allow header of a 405 contains the route's methods.
        response.Headers.Remove("Allow");
        response.ContentType = "text/html; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        response.Headers.ContentSecurityPolicy = Csp;
        var reference = System.Diagnostics.Activity.Current?.Id ?? context.TraceIdentifier;
        return response.WriteAsync(Render(shown, Pages[shown], reference));
    }

    // The trace ID matches the server log entry and is shown on 5xx pages.
    private static string Reference(int status, string reference) => status < 500 ? "" :
        $"<code>{WebUtility.HtmlEncode(reference)}</code>";

    private static string Render(int status, Copy copy, string reference)
    {
        static string E(string value) => WebUtility.HtmlEncode(value);
        return $$"""
            <!doctype html>
            <html lang="en">
              <head>
                <meta charset="utf-8" />
                <meta name="robots" content="noindex,nofollow" />
                <meta name="viewport" content="width=device-width, initial-scale=1" />
                <meta name="color-scheme" content="light dark" />
                <title>{{E(copy.Title)}}</title>
                <link rel="icon" type="image/svg+xml" href="/favicon.svg" />
                <link rel="icon" type="image/x-icon" href="/favicon.ico" sizes="32x32" />
                <link href="/css/fonts.css" rel="stylesheet" />
                <link href="/css/site.css" rel="stylesheet" />
                <script src="/js/theme.js"></script>
              </head>
              <body>
                <main class="auth-page">
                  <section class="auth-box error-box">
                    <h1>{{E(copy.Title)}}</h1>
                    <p>{{E(copy.Message)}} {{E(copy.Hint)}}</p>
                    <button type="button" class="btn btn-outline btn-block" data-back hidden><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M19 12H5M12 19l-7-7 7-7"></path></svg>Go back</button>
                    <p class="error-meta">Error {{status}}{{Reference(status, reference)}}</p>
                  </section>
                </main>
                <script src="/js/status.js" defer></script>
              </body>
            </html>
            """;
    }
}
