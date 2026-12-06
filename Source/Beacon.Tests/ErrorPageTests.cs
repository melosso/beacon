using System.Net;
using Beacon.Middleware;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Beacon.Tests;

[Collection(nameof(BeaconAppCollection))]
public sealed class ErrorPageTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private readonly HttpClient _client = app.Client(authenticated: false);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(HttpResponseMessage Response, string Body)> GetAsync(HttpMethod method, string path)
    {
        var response = await _client.SendAsync(new HttpRequestMessage(method, path), Ct);
        return (response, await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task UnknownPath_ReturnsHardenedPageWithoutReflection()
    {
        var (response, body) = await GetAsync(HttpMethod.Get, "/probe-%3Cscript%3Ex");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains("noindex", string.Join(",", response.Headers.GetValues("X-Robots-Tag")));
        Assert.StartsWith("default-src 'none'", string.Join(",", response.Headers.GetValues("Content-Security-Policy")));
        Assert.DoesNotContain("probe", body);
        Assert.DoesNotContain("script>x", body);
        Assert.DoesNotContain("Reference", body);
    }

    [Fact]
    public async Task WrongMethod_ReturnsNotFound()
    {
        var (missing, missingBody) = await GetAsync(HttpMethod.Get, "/no-such-page");
        var (wrongMethod, wrongMethodBody) = await GetAsync(HttpMethod.Post, "/health");

        Assert.Equal(HttpStatusCode.NotFound, wrongMethod.StatusCode);
        Assert.Equal(missingBody, wrongMethodBody);
        Assert.False(wrongMethod.Content.Headers.Contains("Allow"));
        missing.Dispose();
        wrongMethod.Dispose();
    }

    [Fact]
    public async Task ApiRoot_MatchesUnknownPath()
    {
        var (missing, missingBody) = await GetAsync(HttpMethod.Get, "/no-such-page");
        var (root, rootBody) = await GetAsync(HttpMethod.Get, "/");

        Assert.Equal(HttpStatusCode.NotFound, root.StatusCode);
        Assert.Equal(missingBody, rootBody);
        missing.Dispose();
        root.Dispose();
    }

    [Fact]
    public async Task AnonymousApi_ReturnsUnauthorizedForUnknownRoute()
    {
        var (real, realBody) = await GetAsync(HttpMethod.Get, "/api/buckets");
        var (unknown, unknownBody) = await GetAsync(HttpMethod.Get, "/api/no-such-route");
        var (wrongMethod, wrongMethodBody) = await GetAsync(HttpMethod.Delete, "/api/buckets");

        Assert.Equal(HttpStatusCode.Unauthorized, real.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongMethod.StatusCode);
        Assert.Equal(realBody, unknownBody);
        Assert.Equal(realBody, wrongMethodBody);
        Assert.False(wrongMethod.Content.Headers.Contains("Allow"));
        real.Dispose();
        unknown.Dispose();
        wrongMethod.Dispose();
    }

    [Fact]
    public void HostFiltering_ExcludesFailureMessage() =>
        Assert.False(app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.HostFiltering.HostFilteringOptions>>().Value.IncludeFailureMessage);

    [Fact]
    public async Task ServerError_ShowsEncodedReference()
    {
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext { TraceIdentifier = "<ref>" };
        context.Response.Body = new MemoryStream();

        await ErrorPage.WriteAsync(context, 502);

        context.Response.Body.Position = 0;
        var body = await new StreamReader(context.Response.Body).ReadToEndAsync(Ct);
        Assert.Equal(500, context.Response.StatusCode);
        Assert.Contains("<code>&lt;ref&gt;</code>", body);
    }

    [Theory]
    [InlineData(401, 404)]
    [InlineData(403, 404)]
    [InlineData(405, 404)]
    [InlineData(410, 404)]
    [InlineData(421, 404)]
    [InlineData(418, 400)]
    [InlineData(429, 429)]
    [InlineData(502, 500)]
    [InlineData(503, 503)]
    public void Mask_ReturnsNotFoundForAccessAndRoutingFailures(int status, int shown) =>
        Assert.Equal(shown, ErrorPage.Mask(status));
}
