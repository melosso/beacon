using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Beacon.Tokens;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Beacon.Tests;

[Collection(nameof(BeaconAppCollection))]
public sealed class OneClickTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private readonly HttpClient _client = app.Client();
    private readonly HttpClient _anonymous = app.Client(authenticated: false);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Bucket() => $"b{Guid.NewGuid():N}"[..20];
    private static string Email() => $"{Guid.NewGuid():N}@example.com";
    private static FormUrlEncodedContent OneClick() => new([new("List-Unsubscribe", "One-Click")]);

    private async Task<JsonElement> GenerateAsync(string bucket, string email)
    {
        using var response = await _client.PostAsJsonAsync("/api/tokens/generate",
            new[] { new { bucket, email, permissions = new Dictionary<string, bool> { ["newsletter"] = true, ["offers"] = true }, allowReplay = false, skipConfirmationEmail = true } }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("tokens")[0];
    }

    private async Task<string> CheckAsync(string bucket, string email, string permission = "newsletter")
    {
        using var response = await _client.PostAsJsonAsync("/api/consent/check", new { bucket, email, permission }, Ct);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString()!;
    }

    [Fact]
    public async Task GenerateToken_ReturnsListUnsubscribeHeaders()
    {
        var link = await GenerateAsync(Bucket(), Email());
        var token = link.GetProperty("token").GetString();

        Assert.Equal($"https://beacon-api.example.com/u/{token}", link.GetProperty("url").GetString());
        Assert.Equal($"<https://beacon-api.example.com/u/{token}/one-click>", link.GetProperty("listUnsubscribe").GetString());
        Assert.Equal("List-Unsubscribe=One-Click", link.GetProperty("listUnsubscribePost").GetString());
    }

    [Fact]
    public async Task OneClick_OptsOutWithoutCookieOrAntiforgery()
    {
        var bucket = Bucket();
        var email = Email();
        var token = (await GenerateAsync(bucket, email)).GetProperty("token").GetString();

        using var response = await _anonymous.PostAsync($"/u/{token}/one-click", OneClick(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("opted_out", await CheckAsync(bucket, email));
        Assert.Equal("opted_out", await CheckAsync(bucket, email, "offers"));

        // Repeats change nothing and the single-use preference link stays unclaimed.
        using var again = await _anonymous.PostAsync($"/u/{token}/one-click", OneClick(), Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var page = await _anonymous.GetStringAsync($"/u/{token}", Ct);
        Assert.Contains("<form", page, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OneClick_AcceptsExpiredSignedToken()
    {
        var bucket = Bucket();
        var email = Email();
        await GenerateAsync(bucket, email);
        var expired = app.Services.GetRequiredService<TokenGenerator>().Generate(bucket, email, ["newsletter"], TimeSpan.FromDays(-1));

        using var response = await _anonymous.PostAsync($"/u/{expired}/one-click", OneClick(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("opted_out", await CheckAsync(bucket, email));
    }

    [Fact]
    public async Task OneClick_LeavesArchivedBucketUnchanged()
    {
        var bucket = Bucket();
        var email = Email();
        var token = (await GenerateAsync(bucket, email)).GetProperty("token").GetString();
        using var archive = await _client.PostAsync($"/api/admin/buckets/{bucket}/archive", null, Ct);
        Assert.True(archive.IsSuccessStatusCode);

        using var response = await _anonymous.PostAsync($"/u/{token}/one-click", OneClick(), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }

    [Fact]
    public async Task OneClick_RejectsWrongBodyTamperedTokenAndGet()
    {
        var bucket = Bucket();
        var email = Email();
        var token = (await GenerateAsync(bucket, email)).GetProperty("token").GetString()!;

        using var wrong = await _anonymous.PostAsync($"/u/{token}/one-click", new FormUrlEncodedContent([new("List-Unsubscribe", "yes")]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using var extra = await _anonymous.PostAsync($"/u/{token}/one-click", new FormUrlEncodedContent([new("List-Unsubscribe", "One-Click"), new("action", "x")]), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, extra.StatusCode);
        using var json = await _anonymous.PostAsJsonAsync($"/u/{token}/one-click", new { }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, json.StatusCode);

        var tampered = token[..^4] + (token[^4..] == "AAAA" ? "BBBB" : "AAAA");
        using var bad = await _anonymous.PostAsync($"/u/{tampered}/one-click", OneClick(), Ct);
        Assert.Equal(HttpStatusCode.NotFound, bad.StatusCode);

        using var get = await _anonymous.GetAsync($"/u/{token}/one-click", Ct);
        Assert.Equal(HttpStatusCode.Redirect, get.StatusCode);
        Assert.Equal($"/u/{token}", get.Headers.Location?.OriginalString);

        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }
}

[Collection(nameof(BeaconAppCollection))]
public sealed class DataProtectionTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    [Fact]
    public async Task PreferencePage_StoresAntiforgeryKeysInCoreDirectory()
    {
        using var client = app.Client();
        using var created = await client.PostAsJsonAsync("/api/tokens/generate",
            new[] { new { bucket = "dp", email = $"{Guid.NewGuid():N}@example.com", permissions = new Dictionary<string, bool> { ["newsletter"] = true }, skipConfirmationEmail = true } },
            TestContext.Current.CancellationToken);
        var token = (await created.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken)).GetProperty("tokens")[0].GetProperty("token").GetString();
        using var page = await client.GetAsync($"/u/{token}", TestContext.Current.CancellationToken);

        var keys = Path.Combine(app.Services.GetRequiredService<Beacon.Core.Services.EncryptionService>().CertificatesPath, "keys");
        var ring = app.Services.GetRequiredService<Microsoft.AspNetCore.DataProtection.KeyManagement.IKeyManager>().GetAllKeys();
        Assert.NotEmpty(ring);
        Assert.All(ring, key => Assert.True(File.Exists(Path.Combine(keys, $"key-{key.KeyId}.xml"))));
    }
}
