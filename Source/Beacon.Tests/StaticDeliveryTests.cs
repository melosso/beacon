using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Beacon.Tests;

[Collection(nameof(BeaconAppCollection))]
public sealed class StaticDeliveryTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpResponseMessage> GetAsync(string path, EntityTagHeaderValue? etag = null, bool authenticated = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.AcceptEncoding.ParseAdd("gzip");
        if (etag is not null)
            request.Headers.IfNoneMatch.Add(etag);
        return await app.Client(authenticated).SendAsync(request, Ct);
    }

    [Theory]
    [InlineData("/js/base.js")]
    [InlineData("/js/admin.js")]
    [InlineData("/css/site.css")]
    [InlineData("/lib/scalar/standalone.js")]
    public async Task Assets_AreCompressed(string path)
    {
        using var response = await GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("gzip", response.Content.Headers.ContentEncoding);
    }

    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/admin/login")]
    [InlineData("/admin/config.js")]
    [InlineData("/u/invalid")]
    [InlineData("/api/admin/settings")]
    public async Task DynamicResponses_AreNotCompressed(string path)
    {
        using var response = await GetAsync(path, authenticated: true);
        Assert.Empty(response.Content.Headers.ContentEncoding);
    }

    [Fact]
    public async Task AdminLinks_UsePublicUrl()
    {
        using var config = await GetAsync("/admin/config.js", authenticated: true);
        using var login = await GetAsync("/admin/login");

        Assert.Contains("const PUBLIC_URL = \"https://beacon-api.example.com\";", await config.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Contains("https://beacon-api.example.com", login.Headers.GetValues("Content-Security-Policy").Single());
    }

    [Fact]
    public async Task UnchangedAsset_ReturnsNotModified()
    {
        using var first = await GetAsync("/css/site.css");
        using var second = await GetAsync("/css/site.css", first.Headers.ETag);

        Assert.Equal("no-cache", first.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.NotModified, second.StatusCode);
    }

    [Fact]
    public async Task WebhookErrors_ReturnFiveNewestPerEnabledBucket()
    {
        string[] enabled = [$"a{Guid.NewGuid():N}"[..20], $"b{Guid.NewGuid():N}"[..20]];
        var disabled = $"c{Guid.NewGuid():N}"[..20];
        using (var scope = app.Services.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IWebhookRepository>();
            foreach (var bucket in enabled.Append(disabled))
            {
                await repository.UpsertAsync(new WebhookConfig { Id = Guid.NewGuid(), Bucket = bucket, EncryptedUrl = "", EncryptedMethod = "", IsEnabled = bucket != disabled });
                for (var i = 0; i < 7; i++)
                    await repository.AddErrorAsync(new WebhookDeliveryError { Id = Guid.NewGuid(), Bucket = bucket, ErrorMessage = $"error {i}", OccurredAt = DateTime.UtcNow.AddMinutes(-i) });
            }
        }

        var errors = await app.Client().GetFromJsonAsync<JsonElement>("/api/admin/webhooks/errors", Ct);

        var byBucket = errors.EnumerateArray().ToLookup(e => e.GetProperty("bucket").GetString(), e => e.GetProperty("errorMessage").GetString());
        Assert.All(enabled, b => Assert.Equal(["error 0", "error 1", "error 2", "error 3", "error 4"], byBucket[b]));
        Assert.Empty(byBucket[disabled]);
    }
}
