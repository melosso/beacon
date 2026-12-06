using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Beacon.Core.Security;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Beacon.Tests;

[Collection(nameof(BeaconAppCollection))]
public sealed class SuppressionTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private readonly HttpClient _client = app.Client();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Bucket() => $"b{Guid.NewGuid():N}"[..20];
    private static string Email() => $"{Guid.NewGuid():N}@example.com";
    private string Hash(string email) => app.Services.GetRequiredService<EmailHasher>().Hash(email);

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object body)
    {
        using var response = await _client.PostAsJsonAsync(path, body, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private async Task<string> CheckAsync(string bucket, string email)
    {
        var (status, body) = await PostAsync("/api/consent/check", new { bucket, email, permission = "newsletter" });
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty("status").GetString()!;
    }

    private async Task OptInAsync(string bucket, string email) =>
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in" })).Status);

    private async Task<int> SuppressAsync(string email, bool suppressed)
    {
        var (status, body) = await PostAsync("/api/suppressions", new { items = new[] { new { email, suppressed } } });
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty("changed").GetInt32();
    }

    [Fact]
    public async Task EraseIdentity_KeepsEmailOptedOut()
    {
        var bucket = Bucket();
        var email = Email();
        await OptInAsync(bucket, email);

        using var response = await _client.DeleteAsync($"/api/admin/identities/{Hash(email)}", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("opted_out", await CheckAsync(bucket, email));
        Assert.Equal("opted_out", await CheckAsync(Bucket(), email));
    }

    [Fact]
    public async Task DeleteRecord_SuppressesEmailAfterLastRecord()
    {
        var first = Bucket();
        var second = Bucket();
        var email = Email();
        await OptInAsync(first, email);
        await OptInAsync(second, email);

        using var partial = await _client.DeleteAsync($"/api/admin/buckets/{first}/records/{Hash(email)}", Ct);
        Assert.Equal(HttpStatusCode.OK, partial.StatusCode);
        Assert.Equal("opted_in", await CheckAsync(first, email));
        Assert.Equal("opted_in", await CheckAsync(second, email));

        using var last = await _client.DeleteAsync($"/api/admin/buckets/{second}/records/{Hash(email)}", Ct);
        Assert.Equal(HttpStatusCode.OK, last.StatusCode);
        Assert.Equal("opted_out", await CheckAsync(second, email));
        Assert.Equal("opted_out", await CheckAsync(Bucket(), email));
    }

    [Fact]
    public async Task Suppress_OptsOutEveryBucketUntilLifted()
    {
        var bucket = Bucket();
        var email = Email();
        await OptInAsync(bucket, email);

        Assert.Equal(1, await SuppressAsync(email, true));
        Assert.Equal(0, await SuppressAsync(email, true));
        Assert.Equal("opted_out", await CheckAsync(bucket, email));
        Assert.Equal("opted_out", await CheckAsync(Bucket(), email));
        var (_, batch) = await PostAsync("/api/consent/check/batch", new { items = new[] { new { bucket, email, permission = "newsletter" } } });
        Assert.Equal("opted_out", batch.GetProperty("results")[0].GetProperty("status").GetString());

        // A per-bucket opt-in does not lift a suppression.
        await OptInAsync(bucket, email);
        Assert.Equal("opted_out", await CheckAsync(bucket, email));

        Assert.Equal(1, await SuppressAsync(email, false));
        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }

    [Fact]
    public async Task Suppress_RejectsMissingStateAndInvalidEmailWithIndex()
    {
        var email = Email();
        var missing = await PostAsync("/api/suppressions", new { items = new object[] { new { email, suppressed = true }, new { email } } });
        Assert.Equal(HttpStatusCode.BadRequest, missing.Status);
        var error = missing.Body.GetProperty("errors")[0];
        Assert.Equal("invalid_request", error.GetProperty("code").GetString());
        Assert.Equal(1, error.GetProperty("index").GetInt32());

        var invalid = await PostAsync("/api/suppressions", new { items = new[] { new { email = "not-an-email", suppressed = true } } });
        Assert.Equal("invalid_email", invalid.Body.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.Equal("opted_in", await CheckAsync(Bucket(), email));
    }

    [Fact]
    public async Task SuppressedEmail_PreferenceLinkShowsUnsubscribedPage()
    {
        var bucket = Bucket();
        var email = Email();
        var (_, body) = await PostAsync("/api/tokens/generate", new[] { new { bucket, email, permissions = new Dictionary<string, bool> { ["newsletter"] = true }, skipConfirmationEmail = true } });
        var token = body.GetProperty("tokens")[0].GetProperty("token").GetString();
        await SuppressAsync(email, true);

        var html = await _client.GetStringAsync($"/u/{token}", Ct);

        Assert.DoesNotContain("<form", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AdminToggle_SuppressesAndLiftsByHash()
    {
        var bucket = Bucket();
        var email = Email();
        await OptInAsync(bucket, email);

        using var on = await _client.PutAsJsonAsync($"/api/admin/identities/{Hash(email)}/suppression", new { suppressed = true }, Ct);
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.Equal("opted_out", await CheckAsync(bucket, email));

        using var missing = await _client.PutAsJsonAsync($"/api/admin/identities/{Hash(email)}/suppression", new { }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        using var off = await _client.PutAsJsonAsync($"/api/admin/identities/{Hash(email)}/suppression", new { suppressed = false }, Ct);
        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }
}

[Collection(nameof(BeaconAppCollection))]
public sealed class ImportNotifyTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BatchWrites_WithNotifyFalse_SendNoWebhooks()
    {
        var webhooks = new SubmissionFormServiceTests.InMemoryWebhookService();
        using var factory = app.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<Beacon.Core.Services.IWebhookService>(webhooks)));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", BeaconApp.ApiKey);
        var bucket = $"b{Guid.NewGuid():N}"[..20];
        var email = $"{Guid.NewGuid():N}@example.com";
        var item = new { bucket, email, permission = "newsletter", status = "opted_in" };

        using var quiet = await client.PostAsJsonAsync("/api/consent/override/batch", new { items = new[] { item }, notify = false }, Ct);
        using var quietSuppress = await client.PostAsJsonAsync("/api/suppressions", new { items = new[] { new { email, suppressed = true } }, notify = false }, Ct);
        Assert.Equal(HttpStatusCode.OK, quiet.StatusCode);
        Assert.Equal(HttpStatusCode.OK, quietSuppress.StatusCode);
        Assert.Empty(webhooks.TriggeredWebhooks);

        using var loud = await client.PostAsJsonAsync("/api/suppressions", new { items = new[] { new { email, suppressed = false } } }, Ct);
        Assert.Single(webhooks.TriggeredWebhooks);
    }
}

public sealed class IdentitySuppressionConflictTests
{
    public class ConflictingRepository : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            throw new Microsoft.EntityFrameworkCore.DbUpdateException("conflict", new InvalidOperationException("UNIQUE constraint failed: Suppressions.EmailHash"));
    }

    [Fact]
    public async Task SetIdentitySuppression_ReturnsOkForConcurrentDuplicate()
    {
        var repository = System.Reflection.DispatchProxy.Create<Beacon.Core.Services.IConsentRepository, ConflictingRepository>();
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();

        var result = await Beacon.Api.AdminEndpoints.SetIdentitySuppression(new string('a', 64), context, new(true), repository,
            new SubmissionFormServiceTests.InMemoryWebhookService(), null!, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<Program>.Instance);

        Assert.Equal(200, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(result).StatusCode);
    }
}
