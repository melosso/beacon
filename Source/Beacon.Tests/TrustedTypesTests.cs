using Xunit;

namespace Beacon.Tests;

[Collection(nameof(BeaconAppCollection))]
public sealed class TrustedTypesTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private readonly HttpClient _client = app.Client(authenticated: false);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<string> CspAsync(string path)
    {
        using var response = await _client.GetAsync(path, Ct);
        return string.Join(",", response.Headers.GetValues("Content-Security-Policy"));
    }

    [Fact]
    public async Task AdminPages_EnforceTrustedTypes()
    {
        var csp = await CspAsync("/admin/login");

        Assert.Contains("require-trusted-types-for 'script'", csp);
        Assert.Contains("trusted-types lit-html beacon-embed", csp);
    }

    [Fact]
    public async Task OpenApiPage_LeavesTrustedTypesOff() =>
        Assert.DoesNotContain("trusted-types", await CspAsync("/openapi"));
}
