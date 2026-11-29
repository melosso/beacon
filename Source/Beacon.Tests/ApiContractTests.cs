using System.Runtime.CompilerServices;
using Beacon.Api;
using Beacon.Core.Models;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Xunit;

namespace Beacon.Tests;

public class ApiContractTests
{
    [Theory]
    [InlineData("opted_in", ConsentStatus.OptedIn)]
    [InlineData("opted_out", ConsentStatus.OptedOut)]
    [InlineData(" OPTED_OUT ", ConsentStatus.OptedOut)]
    [InlineData("OptedIn", ConsentStatus.OptedIn)]
    [InlineData("optedout", ConsentStatus.OptedOut)]
    public void TryParseSettable_AcceptsCanonicalAndLegacyValues(string value, ConsentStatus expected)
    {
        Assert.True(ConsentStatusWire.TryParseSettable(value, out var status));
        Assert.Equal(expected, status);
        Assert.True(ConsentStatusWire.TryParseSettable(status.ToWire(), out var roundTrip));
        Assert.Equal(expected, roundTrip);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("7")]
    [InlineData("OptedIn,OptedOut")]
    [InlineData("PendingConfirmation")]
    [InlineData("pending")]
    [InlineData("")]
    [InlineData(null)]
    public void TryParseSettable_RejectsNumbersFlagsAndPending(string? value) =>
        Assert.False(ConsentStatusWire.TryParseSettable(value, out _));

    [Fact]
    public void ToWire_ReturnsOptedOutForPending() =>
        Assert.Equal(ConsentStatusWire.OptedOut, ConsentStatus.PendingConfirmation.ToWire());

    [Theory]
    [InlineData(400, ApiErrorCode.InvalidRequest)]
    [InlineData(401, ApiErrorCode.Unauthorized)]
    [InlineData(404, ApiErrorCode.NotFound)]
    [InlineData(415, ApiErrorCode.UnsupportedMediaType)]
    [InlineData(429, ApiErrorCode.RateLimited)]
    [InlineData(503, ApiErrorCode.ServerError)]
    public void ForStatus_SetsCode(int status, string code) => Assert.Equal(code, ApiError.ForStatus(status).Errors[0].Code);

    // Approved contract: any API change fails this test. Set BEACON_UPDATE_OPENAPI=1 to rewrite the snapshot, then review its diff.
    [Theory]
    [InlineData("v1")]
    public async Task OpenApiDocument_MatchesApprovedContract(string name)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var app = EndpointAuthorizationTests.BuildApp(services => services.AddEndpointsApiExplorer().AddBeaconOpenApi());
        // Starting the app copies the mapped endpoints into the data source that API explorer reads.
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync(ct);
        var document = await app.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>(name).GetOpenApiDocumentAsync(ct);
        var actual = (await document.SerializeAsJsonAsync(OpenApiSpecVersion.OpenApi3_2, ct)).ReplaceLineEndings("\n") + "\n";

        var path = Path.Combine(SourceDirectory(), $"openapi.{name}.json");
        if (Environment.GetEnvironmentVariable("BEACON_UPDATE_OPENAPI") == "1")
            await File.WriteAllTextAsync(path, actual, ct);

        Assert.Equal((await File.ReadAllTextAsync(path, ct)).ReplaceLineEndings("\n"), actual);
    }

    [Fact]
    public void VersionedAndLatestRoutes_AreIdentical()
    {
        var routes = EndpointAuthorizationTests.MapAll();
        var versioned = routes.Where(r => r.Key.Contains(" /api/v1/")).ToDictionary(r => r.Key.Replace("/api/v1/", "/api/"), r => r.Value);
        Assert.NotEmpty(versioned);
        Assert.All(versioned, r => Assert.Equal(r.Value, routes[r.Key]));
    }

    private static string SourceDirectory([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;
}
