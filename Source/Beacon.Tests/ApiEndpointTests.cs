using Beacon.Core.Models;
using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Beacon.Tests;

[CollectionDefinition(nameof(BeaconAppCollection), DisableParallelization = true)]
public sealed class BeaconAppCollection;

/// <summary>Production pipeline of Beacon on a private SQLite database, configured through environment variables.</summary>
public sealed class BeaconApp : WebApplicationFactory<Program>
{
    public const string ApiKey = "test-admin-key-0123456789abcdefghijklmnopqrstuvwxyz";
    private readonly string _directory = Directory.CreateTempSubdirectory("beacon-api-").FullName;

    public BeaconApp()
    {
        // Program reads these before the host is built; WebApplicationFactory settings apply too late.
        Environment.SetEnvironmentVariable("ASPNETCORE_ENVIRONMENT", "Production");
        Environment.SetEnvironmentVariable("SIGNING_KEY", Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray()));
        Environment.SetEnvironmentVariable("ENCRYPTION_KEY", Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray()));
        Environment.SetEnvironmentVariable("PEPPER", Convert.ToBase64String(Guid.NewGuid().ToByteArray().Concat(Guid.NewGuid().ToByteArray()).ToArray()));
        Environment.SetEnvironmentVariable("ADMIN_API_KEY", ApiKey);
        Environment.SetEnvironmentVariable("PUBLIC_URL", "https://beacon-api.example.com");
        Environment.SetEnvironmentVariable("DATABASE_PROVIDER", "sqlite");
        Environment.SetEnvironmentVariable("CONNECTION_STRING", $"Data Source={Path.Combine(_directory, "beacon.db")}");
        Environment.SetEnvironmentVariable("API_PORT", FreePort().ToString());
        Environment.SetEnvironmentVariable("ADMIN_PORT", FreePort().ToString());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Production");

    public HttpClient Client(bool authenticated = true)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (authenticated)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { _ = 0; } // SQLite can retain the file until the pool clears.
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}

[Collection(nameof(BeaconAppCollection))]
public sealed class ApiEndpointTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    private readonly HttpClient _client = app.Client();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Bucket() => $"b{Guid.NewGuid():N}"[..20];
    private static string Email() => $"{Guid.NewGuid():N}@example.com";

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object body)
    {
        using var response = await _client.PostAsJsonAsync(path, body, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private async Task<string> CheckAsync(string bucket, string email, string permission = "newsletter")
    {
        var (status, body) = await PostAsync("/api/consent/check", new { bucket, email, permission });
        Assert.Equal(HttpStatusCode.OK, status);
        return body.GetProperty("status").GetString()!;
    }

    private static void AssertError(HttpStatusCode expectedStatus, string code, (HttpStatusCode Status, JsonElement Body) result, int? index = null)
    {
        Assert.Equal(expectedStatus, result.Status);
        Assert.False(result.Body.GetProperty("success").GetBoolean());
        Assert.Equal(code, result.Body.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(result.Body.GetProperty("errors")[0].GetProperty("message").GetString()));
        if (index is not null)
            Assert.Equal(index, result.Body.GetProperty("errors")[0].GetProperty("index").GetInt32());
    }

    [Theory]
    [InlineData("POST", "/consent/check")]
    [InlineData("POST", "/consent/override")]
    [InlineData("POST", "/tokens/generate")]
    [InlineData("GET", "/bucket/crm/records")]
    [InlineData("GET", "/buckets")]
    [InlineData("QUERY", "/consent/check")]
    public async Task IntegrationRoutes_RequireApiKey(string method, string route)
    {
        using var anonymous = app.Client(authenticated: false);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api" + route) { Content = method is "POST" or "QUERY" ? JsonContent.Create(new { }) : null };
        using var response = await anonymous.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("unauthorized", (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")[0].GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("/api/consent/check/batch")]
    [InlineData("/api/consent/override/batch")]
    public async Task BatchRoutes_RequireApiKey(string path)
    {
        using var anonymous = app.Client(authenticated: false);
        using var response = await anonymous.PostAsJsonAsync(path, new { items = Array.Empty<object>() }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task SqliteConnections_UseMemoryTempStore()
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Beacon.Storage.BeaconDbContext>();
        // 2 = MEMORY.
        Assert.Equal(2, await db.Database.SqlQuery<int>($"SELECT temp_store AS Value FROM pragma_temp_store").SingleAsync(Ct));
    }

    [Fact]
    public async Task Override_SetsStatusThatCheckReturns()
    {
        var bucket = Bucket();
        var email = Email();
        Assert.Equal("opted_in", await CheckAsync(bucket, email));

        var legacy = await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "OptedOut" });
        Assert.Equal(HttpStatusCode.OK, legacy.Status);
        Assert.Equal("opted_out", await CheckAsync(bucket, email.ToUpperInvariant()));

        var canonical = await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in" });
        Assert.Equal(HttpStatusCode.OK, canonical.Status);
        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }

    [Fact]
    public async Task Override_RejectsInvalidInputWithCodes()
    {
        var bucket = Bucket();
        var email = Email();
        AssertError(HttpStatusCode.BadRequest, "invalid_status", await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "7" }));
        AssertError(HttpStatusCode.BadRequest, "invalid_status", await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "PendingConfirmation" }));
        AssertError(HttpStatusCode.BadRequest, "invalid_email", await PostAsync("/api/consent/override", new { bucket, email = "nope", permission = "newsletter", status = "opted_in" }));
        AssertError(HttpStatusCode.BadRequest, "invalid_bucket", await PostAsync("/api/consent/override", new { bucket = "1bad bucket", email, permission = "newsletter", status = "opted_in" }));
        AssertError(HttpStatusCode.BadRequest, "invalid_permission", await PostAsync("/api/consent/override", new { bucket, email, permission = "", status = "opted_in" }));
        AssertError(HttpStatusCode.BadRequest, "invalid_name", await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in", name = new string('n', 251) }));
        var tooManyFields = Enumerable.Range(0, 51).ToDictionary(i => $"f{i}", i => "v");
        AssertError(HttpStatusCode.BadRequest, "invalid_custom_fields", await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in", customFields = tooManyFields }));
        AssertError(HttpStatusCode.BadRequest, "invalid_custom_fields", await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in", customFields = new Dictionary<string, string> { ["k"] = new('v', 1001) } }));

        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }

    [Fact]
    public async Task OverrideBatch_WritesNothingIfAnyItemIsInvalid()
    {
        var bucket = Bucket();
        var email = Email();
        var invalid = await PostAsync("/api/consent/override/batch", new
        {
            items = new object[]
            {
                new { bucket, email, permission = "newsletter", status = "opted_out" },
                new { bucket, email = "nope", permission = "newsletter", status = "opted_out" }
            }
        });

        AssertError(HttpStatusCode.BadRequest, "invalid_email", invalid, index: 1);
        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }

    [Fact]
    public async Task OverrideBatch_AppliesItemsInOrder()
    {
        var bucket = Bucket();
        var a = Email();
        var b = Email();
        var result = await PostAsync("/api/consent/override/batch", new
        {
            items = new object[]
            {
                new { bucket, email = a, permission = "newsletter", status = "opted_out" },
                new { bucket, email = b, permission = "newsletter", status = "opted_out" },
                new { bucket, email = a, permission = "newsletter", status = "opted_in" }
            }
        });

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.True(result.Body.GetProperty("success").GetBoolean());
        Assert.Equal(3, result.Body.GetProperty("updatedConsents").GetInt32());
        Assert.Equal("opted_in", await CheckAsync(bucket, a));
        Assert.Equal("opted_out", await CheckAsync(bucket, b));
    }

    [Fact]
    public async Task OverrideBatch_RejectsEmptyAndOversizedBatches()
    {
        AssertError(HttpStatusCode.BadRequest, "invalid_request", await PostAsync("/api/consent/override/batch", new { items = Array.Empty<object>() }));
        AssertError(HttpStatusCode.BadRequest, "invalid_request", await PostAsync("/api/consent/override/batch", new { }));
        var item = new { bucket = "crm", email = "a@example.com", permission = "newsletter", status = "opted_in" };
        AssertError(HttpStatusCode.BadRequest, "too_many_items", await PostAsync("/api/consent/override/batch", new { items = Enumerable.Repeat(item, 1001) }));
    }

    [Fact]
    public async Task Query_ChecksConsentWithBody()
    {
        var bucket = Bucket();
        var email = Email();
        await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_out" });

        using var single = new HttpRequestMessage(new HttpMethod("QUERY"), "/api/consent/check") { Content = JsonContent.Create(new { bucket, email, permission = "newsletter" }) };
        using var singleResponse = await _client.SendAsync(single, Ct);
        Assert.Equal(HttpStatusCode.OK, singleResponse.StatusCode);
        Assert.Equal("opted_out", (await singleResponse.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString());

        using var batch = new HttpRequestMessage(new HttpMethod("QUERY"), "/api/consent/check/batch") { Content = JsonContent.Create(new { items = new[] { new { bucket, email, permission = "newsletter" } } }) };
        using var batchResponse = await _client.SendAsync(batch, Ct);
        Assert.Equal("opted_out", (await batchResponse.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("results")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task Buckets_ReturnsBucketsWithPermissions()
    {
        var bucket = Bucket().ToLowerInvariant();
        await PostAsync("/api/consent/override", new { bucket, email = Email(), permission = "newsletter", status = "opted_in" });

        var body = await _client.GetFromJsonAsync<JsonElement>("/api/buckets", Ct);
        var match = body.GetProperty("buckets").EnumerateArray().Single(b => b.GetProperty("name").GetString() == bucket);
        Assert.Equal(["newsletter"], match.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
        Assert.Equal(1, match.GetProperty("totalRecords").GetInt32());
        Assert.Equal(match.GetProperty("totalConsents").GetInt32() - match.GetProperty("optedInConsents").GetInt32(), match.GetProperty("optedOutConsents").GetInt32());
        Assert.False(match.GetProperty("isArchived").GetBoolean());
    }

    [Fact]
    public async Task CheckBatch_ReturnsResultsInRequestOrder()
    {
        var bucket = Bucket();
        var other = Bucket();
        var optedOut = Email();
        var unknown = Email();
        await PostAsync("/api/consent/override", new { bucket, email = optedOut, permission = "newsletter", status = "opted_out" });
        await PostAsync("/api/consent/override", new { bucket = other, email = optedOut, permission = "offers", status = "opted_out" });

        var result = await PostAsync("/api/consent/check/batch", new
        {
            items = new object[]
            {
                new { bucket, email = unknown, permission = "newsletter" },
                new { bucket, email = optedOut, permission = "newsletter" },
                new { bucket, email = optedOut, permission = "offers" },
                new { bucket = other, email = optedOut.ToUpperInvariant(), permission = "offers" },
                new { bucket = other, email = optedOut, permission = "newsletter" }
            }
        });

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var statuses = result.Body.GetProperty("results").EnumerateArray().Select(r => r.GetProperty("status").GetString()).ToList();
        Assert.Equal(["opted_in", "opted_out", "opted_in", "opted_out", "opted_in"], statuses);
        AssertError(HttpStatusCode.BadRequest, "invalid_permission", await PostAsync("/api/consent/check/batch", new { items = new[] { new { bucket, email = unknown, permission = "" } } }), index: 0);
    }

    [Fact]
    public async Task GenerateToken_IssuesWorkingPreferenceLink()
    {
        var bucket = Bucket();
        var email = Email();
        var result = await PostAsync("/api/tokens/generate", new[] { new { bucket, email, permissions = new Dictionary<string, bool> { ["newsletter"] = true }, skipConfirmationEmail = true } });

        Assert.Equal(HttpStatusCode.OK, result.Status);
        var token = result.Body.GetProperty("tokens")[0].GetProperty("token").GetString();
        using var page = await _client.GetAsync($"/u/{token}", Ct);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Equal("opted_in", await CheckAsync(bucket, email));
    }

    [Fact]
    public async Task GenerateToken_RejectsInvalidItemsWithIndex()
    {
        var permissions = new Dictionary<string, bool> { ["newsletter"] = true };
        AssertError(HttpStatusCode.BadRequest, "invalid_request", await PostAsync("/api/tokens/generate", new object?[] { null }), index: 0);
        AssertError(HttpStatusCode.BadRequest, "invalid_expiry_days", await PostAsync("/api/tokens/generate", new[] { new { bucket = "crm", email = Email(), permissions, expiryDays = 0 } }), index: 0);
        AssertError(HttpStatusCode.BadRequest, "invalid_language", await PostAsync("/api/tokens/generate", new[] { new { bucket = "crm", email = Email(), permissions, language = "xx" } }), index: 0);
        AssertError(HttpStatusCode.BadRequest, "invalid_permission", await PostAsync("/api/tokens/generate", new object[] { new { bucket = "crm", email = Email(), permissions }, new { bucket = "crm", email = Email() } }), index: 1);
        AssertError(HttpStatusCode.BadRequest, "invalid_request", await PostAsync("/api/tokens/generate", Array.Empty<object>()));
    }

    [Fact]
    public async Task Records_ReturnsDecryptedContactsInPages()
    {
        var bucket = Bucket();
        var emails = Enumerable.Range(0, 3).Select(_ => Email()).ToList();
        foreach (var email in emails)
            await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_out", name = "Ann", customFields = new Dictionary<string, string> { ["source"] = "crm" } });

        using var all = await _client.GetAsync($"/api/bucket/{bucket}/records", Ct);
        var body = await all.Content.ReadFromJsonAsync<JsonElement>(Ct);
        // No limit: one page of the default size, without a record count.
        Assert.Equal(3, body.GetProperty("records").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("next").ValueKind);
        Assert.False(body.TryGetProperty("totalRecords", out _));
        Assert.All(body.GetProperty("records").EnumerateArray(), r =>
        {
            Assert.Contains(r.GetProperty("email").GetString(), emails);
            Assert.Equal("Ann", r.GetProperty("name").GetString());
            Assert.False(r.TryGetProperty("encryptedEmail", out _));
            Assert.False(r.GetProperty("permissions").GetProperty("newsletter").GetBoolean());
        });

        var seen = new List<string>();
        string? after = null;
        do
        {
            using var response = await _client.GetAsync($"/api/bucket/{bucket}/records?limit=2{(after is null ? "" : $"&after={after}")}", Ct);
            var page = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            seen.AddRange(page.GetProperty("records").EnumerateArray().Select(r => r.GetProperty("email").GetString()!));
            after = page.GetProperty("next").GetString();
        } while (after is not null);
        Assert.Equal(emails.Order(), seen.Order());
    }

    [Fact]
    public async Task Records_RejectsInvalidPagingWithCodes()
    {
        foreach (var (query, code) in new[] { ("limit=0", "invalid_limit"), ("limit=1001", "invalid_limit"), ("limit=2&after=zz", "invalid_cursor") })
        {
            using var response = await _client.GetAsync($"/api/bucket/crm/records?{query}", Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal(code, (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")[0].GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task ArchivedBucket_RejectsWritesWithConflict()
    {
        var bucket = Bucket();
        var email = Email();
        await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in" });
        using var archive = await _client.PostAsync($"/api/admin/buckets/{bucket}/archive", null, Ct);
        Assert.True(archive.IsSuccessStatusCode, $"archive returned {(int)archive.StatusCode}");

        AssertError(HttpStatusCode.Conflict, "bucket_archived", await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_out" }));
        AssertError(HttpStatusCode.Conflict, "bucket_archived", await PostAsync("/api/consent/override/batch", new { items = new[] { new { bucket, email, permission = "newsletter", status = "opted_out" } } }), index: 0);
        AssertError(HttpStatusCode.Conflict, "bucket_archived", await PostAsync("/api/tokens/generate", new[] { new { bucket, email, permissions = new Dictionary<string, bool> { ["newsletter"] = false } } }), index: 0);
    }

    [Fact]
    public async Task AdminSearch_FindsSubscriberByEmailOrId()
    {
        var bucket = Bucket();
        var email = Email();
        await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in" });
        await PostAsync("/api/consent/override", new { bucket, email = Email(), permission = "newsletter", status = "opted_in" });

        var byEmail = await SearchAsync(email);
        var hash = byEmail.GetProperty("emailHash").GetString()!;
        Assert.Equal(email, byEmail.GetProperty("email").GetString());
        Assert.Equal(hash, (await SearchAsync(hash)).GetProperty("emailHash").GetString());

        async Task<JsonElement> SearchAsync(string text)
        {
            JsonElement match = default;
            foreach (var path in new[] { "identities?searchType=any&", $"buckets/{bucket}/records?searchType=any&", $"audit?bucket={bucket}&" })
            {
                var found = await _client.GetFromJsonAsync<JsonElement>($"/api/admin/{path}search={Uri.EscapeDataString(text)}", Ct);
                match = Assert.Single(found.GetProperty("records").EnumerateArray().ToArray());
            }
            return match;
        }
    }

    [Fact]
    public async Task BucketChanges_AreAudited_AndBucketDeletionKeepsConsentHistory()
    {
        var bucket = Bucket();
        await PostAsync("/api/consent/override", new { bucket, email = Email(), permission = "newsletter", status = "opted_out" });
        foreach (var (method, path) in new[]
        {
            ("POST", "permissions"), ("POST", "archive"), ("POST", "unarchive"), ("DELETE", "permissions/offers"), ("DELETE", ""),
        })
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/admin/buckets/{bucket}/{path}".TrimEnd('/'))
            {
                Content = path == "permissions" ? JsonContent.Create(new { permission = "offers" }) : null
            };
            using var response = await _client.SendAsync(request, Ct);
            Assert.True(response.IsSuccessStatusCode, $"{method} {path} returned {(int)response.StatusCode}");
        }

        async Task<JsonElement> AuditAsync(string type) =>
            (await _client.GetFromJsonAsync<JsonElement>($"/api/admin/audit?bucket={bucket}&type={type}", Ct)).GetProperty("records");

        var configuration = await AuditAsync("Configuration");
        Assert.Equal(
            [BucketEventType.Deleted, BucketEventType.PermissionRemoved, BucketEventType.Unarchived, BucketEventType.Archived, BucketEventType.PermissionAdded],
            configuration.EnumerateArray().Select(e => e.GetProperty("action").GetString()));
        Assert.All(configuration.EnumerateArray(), e => Assert.Equal(JsonValueKind.Null, e.GetProperty("displayId").ValueKind));
        Assert.Equal("offers", configuration[1].GetProperty("permission").GetString());
        Assert.Equal(1, (await AuditAsync("ConsentChange")).GetArrayLength());
    }

    [Fact]
    public async Task ProtocolErrors_ReturnApiErrorBodies()
    {
        using var malformed = await _client.PostAsync("/api/consent/check", new StringContent("{bad", Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal("invalid_request", (await malformed.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")[0].GetProperty("code").GetString());

        using var wrongType = await _client.PostAsync("/api/consent/check", new StringContent("x", Encoding.UTF8, "text/plain"), Ct);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode);
        Assert.Equal("unsupported_media_type", (await wrongType.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")[0].GetProperty("code").GetString());

        using var wrongMethod = await _client.GetAsync("/api/consent/check", Ct);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, wrongMethod.StatusCode);
        Assert.Equal("method_not_allowed", (await wrongMethod.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")[0].GetProperty("code").GetString());

        using var unknown = await _client.GetAsync("/api/nope", Ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("not_found", (await unknown.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors")[0].GetProperty("code").GetString());
    }

    [Fact]
    public async Task UnknownPagePath_ReturnsHtmlNotFoundPage()
    {
        using var response = await _client.GetAsync("/no-such-page", Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ApiResponses_AreNotCacheable()
    {
        using var response = await _client.PostAsJsonAsync("/api/consent/check", new { bucket = "crm", email = Email(), permission = "newsletter" }, Ct);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task ApiResponses_IncludeRateLimitHeaders()
    {
        using var first = await _client.PostAsJsonAsync("/api/consent/check", new { bucket = "crm", email = Email(), permission = "newsletter" }, Ct);
        using var second = await _client.PostAsJsonAsync("/api/consent/check", new { bucket = "crm", email = "nope", permission = "newsletter" }, Ct);

        Assert.Matches("^\"global\";q=[0-9]+;w=60$", first.Headers.GetValues("RateLimit-Policy").Single());
        var remaining = (HttpResponseMessage r) => int.Parse(System.Text.RegularExpressions.Regex.Match(r.Headers.GetValues("RateLimit").Single(), "^\"global\";r=([0-9]+)$").Groups[1].Value);
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        Assert.True(remaining(second) < remaining(first));
    }

    [Fact]
    public async Task Subscribe_UnknownForm_ReturnsNotFound()
    {
        using var anonymous = app.Client(authenticated: false);
        using var response = await anonymous.PostAsJsonAsync($"/api/submission/{Guid.NewGuid()}/subscribe", new { email = Email() }, Ct);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task OpenApiDocument_IsServed()
    {
        using var anonymous = app.Client(authenticated: false);
        var document = await anonymous.GetFromJsonAsync<JsonElement>("/openapi/v1.json", Ct);
        Assert.Equal("3.2.0", document.GetProperty("openapi").GetString());
        Assert.Matches(@"^\d+\.\d+\.\d+", document.GetProperty("info").GetProperty("version").GetString());
        var paths = document.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/api/consent/check", paths);
        Assert.Contains("/api/consent/override/batch", paths);
        Assert.Contains("/api/consent/check/batch", paths);
        Assert.DoesNotContain(paths, p => p.StartsWith("/api/admin", StringComparison.Ordinal));
    }

    private async Task<(Guid Id, string Username)> CreateUserAsync(string role = "admin")
    {
        var username = $"u{Guid.NewGuid():N}"[..20];
        var (status, body) = await PostAsync("/api/admin/users", new { username, password = "First-password-1", role });
        Assert.Equal(HttpStatusCode.OK, status);
        return (body.GetProperty("id").GetGuid(), username);
    }

    private string SessionCookie(string username, DateTimeOffset signIn)
    {
        var key = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitor<Beacon.Security.JwtAuthOptions>>().Get(Beacon.Security.JwtAuthExtensions.SchemeName).SigningKey;
        return $"{Beacon.Security.JwtAuthHandler.CookieName}={Beacon.Security.JwtAuthHandler.CreateToken(key, username, DateTimeOffset.UtcNow.AddHours(1), "admin", authTime: signIn)}";
    }

    private async Task<HttpResponseMessage> SendWithCookieAsync(HttpMethod method, string path, string cookie, object? body = null, string? origin = "http://localhost", string? apiKey = null)
    {
        using var client = app.Client(authenticated: false);
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("Cookie", cookie);
        if (origin is not null) request.Headers.Add("Origin", origin);
        if (apiKey is not null) request.Headers.Add("X-Api-Key", apiKey);
        return await client.SendAsync(request, Ct);
    }

    [Theory]
    [InlineData("password")]
    [InlineData("api-key")]
    public async Task OwnCredentialChange_EndsEarlierSessionsAndRenewsTheCaller(string change)
    {
        var (id, username) = await CreateUserAsync();
        var cookie = SessionCookie(username, DateTimeOffset.UtcNow.AddMinutes(-5));
        using var before = await SendWithCookieAsync(HttpMethod.Get, "/api/admin/auth/me", cookie);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using var changed = change == "password"
            ? await SendWithCookieAsync(HttpMethod.Patch, $"/api/admin/users/{id}/password", cookie, new { currentPassword = "First-password-1", newPassword = "Second-password-2" })
            : await SendWithCookieAsync(HttpMethod.Post, $"/api/admin/users/{id}/api-key", cookie);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);

        using var old = await SendWithCookieAsync(HttpMethod.Get, "/api/admin/auth/me", cookie);
        using var renewed = await SendWithCookieAsync(HttpMethod.Get, "/api/admin/auth/me", changed.Headers.GetValues("Set-Cookie").Single().Split(';')[0]);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
    }

    [Fact]
    public async Task AdminPasswordReset_EndsTheUsersSessionAndNewLoginWorks()
    {
        var (id, username) = await CreateUserAsync();
        var cookie = SessionCookie(username, DateTimeOffset.UtcNow.AddMinutes(-5));

        using var reset = await _client.PatchAsJsonAsync($"/api/admin/users/{id}/password", new { newPassword = "Second-password-2" }, Ct);
        Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
        Assert.False(reset.Headers.Contains("Set-Cookie"));

        using var old = await SendWithCookieAsync(HttpMethod.Get, "/api/admin/auth/me", cookie);
        var (login, _) = await PostAsync("/api/admin/auth", new { username, password = "Second-password-2" });
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login);
    }

    [Fact]
    public async Task ApiKeyHeader_TakesPrecedenceOverTheSessionCookie()
    {
        using var response = await SendWithCookieAsync(HttpMethod.Get, "/api/admin/settings", $"{Beacon.Security.JwtAuthHandler.CookieName}=junk", apiKey: BeaconApp.ApiKey);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("evil.example", HttpStatusCode.BadRequest)]
    [InlineData("beacon-api.example.com", HttpStatusCode.OK)]
    [InlineData("localhost:5000", HttpStatusCode.OK)]
    [InlineData("127.0.0.1", HttpStatusCode.OK)]
    public async Task HostHeader_AcceptsConfiguredHostsOnly(string host, HttpStatusCode expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Host = host;
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("https://evil.example.com", false, HttpStatusCode.Forbidden)]
    [InlineData("null", false, HttpStatusCode.Forbidden)]
    [InlineData(null, false, HttpStatusCode.Forbidden)]
    [InlineData("http://localhost", false, HttpStatusCode.OK)]
    [InlineData("http://localhost:5001", false, HttpStatusCode.OK)]
    [InlineData("https://evil.example.com", true, HttpStatusCode.OK)]
    public async Task CookieRequest_RequiresATrustedOrigin(string? origin, bool apiKey, HttpStatusCode expected)
    {
        var (bucket, email) = (Bucket(), Email());
        await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in" });
        var (_, username) = await CreateUserAsync();

        using var response = await SendWithCookieAsync(HttpMethod.Post, $"/api/admin/buckets/{bucket}/archive", SessionCookie(username, DateTimeOffset.UtcNow), origin: origin, apiKey: apiKey ? BeaconApp.ApiKey : null);

        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("/u/token/one-click")]
    [InlineData("/confirm/token")]
    [InlineData("/api/submission/00000000-0000-0000-0000-000000000000/subscribe")]
    public void PublicRoutes_AreExemptFromTheOriginCheck(string path)
    {
        var request = new Microsoft.AspNetCore.Http.DefaultHttpContext().Request;
        (request.Method, request.Path) = ("POST", path);
        request.Headers.Cookie = $"{Beacon.Security.JwtAuthHandler.CookieName}=x";
        request.Headers.Origin = "https://customer.example.com";

        Assert.True(Beacon.Security.OriginGuard.Allows(request, []));
        request.Path = "/api/admin/cache";
        Assert.False(Beacon.Security.OriginGuard.Allows(request, []));
    }

    private sealed class SlowWebhookService : SubmissionFormServiceTests.InMemoryWebhookService, Beacon.Core.Services.IWebhookService
    {
        public bool Completed { get; private set; }

        async Task Beacon.Core.Services.IWebhookService.TriggerWebhookAsync(string bucket, WebhookTriggerData data)
        {
            await Task.Delay(300, Ct);
            Completed = true;
        }
    }

    [Fact]
    public async Task GenerateToken_QueuesTheWebhookBeforeTheResponse()
    {
        var webhooks = new SlowWebhookService();
        await using var factory = app.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddScoped<Beacon.Core.Services.IWebhookService>(_ => webhooks)));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", BeaconApp.ApiKey);

        using var response = await client.PostAsJsonAsync("/api/tokens/generate", new[] { new { bucket = Bucket(), email = Email(), permissions = new { newsletter = true } } }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(webhooks.Completed);
    }

    [Theory]
    [InlineData("tokens/export")]
    [InlineData("records/export")]
    public async Task BucketExport_ReportsLinkExpiryAndLimitsIt(string route)
    {
        var (bucket, email) = (Bucket(), Email());
        await PostAsync("/api/consent/override", new { bucket, email, permission = "newsletter", status = "opted_in" });
        var path = $"/api/admin/buckets/{bucket}/{route}";

        using var response = await _client.PostAsJsonAsync(path, new { format = "json", includeTracking = true, expiryDays = 3650 }, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expiresAt = System.Text.RegularExpressions.Regex.Match(body, "\"expiresAt\": ?\"([^\"]+)\"").Groups[1].Value;
        Assert.InRange(DateTimeOffset.Parse(expiresAt, System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.UtcNow.AddDays(3649), DateTimeOffset.UtcNow.AddDays(3651));
        AssertError(HttpStatusCode.BadRequest, "invalid_expiry_days", await PostAsync(path, new { format = "json", includeTracking = true, expiryDays = 3651 }));
        AssertError(HttpStatusCode.BadRequest, "invalid_expiry_days", await PostAsync(path, new { format = "json", includeTracking = true, expiryDays = int.MaxValue }));
    }

    private static object Form(string permission = "newsletter", object? customFields = null, string? name = null) => new
    {
        name = name ?? "Signup", bucket = Bucket(), permission, allowedOrigins = new[] { "https://example.com" }, disableRedirects = true, customFields
    };

    [Fact]
    public async Task SubmissionForm_ValidatesCustomFields()
    {
        var (status, form) = await PostAsync("/api/admin/submissions", Form(customFields: new Dictionary<string, string> { ["source"] = "web" }));
        Assert.Equal(HttpStatusCode.OK, status);

        foreach (var invalid in new Dictionary<string, string>[] { new() { [""] = "x" }, new() { ["k"] = new('v', 1001) }, Enumerable.Range(0, 51).ToDictionary(i => $"k{i}", _ => "v") })
        {
            AssertError(HttpStatusCode.BadRequest, "invalid_custom_fields", await PostAsync("/api/admin/submissions", Form(customFields: invalid)));
            using var update = await _client.PutAsJsonAsync($"/api/admin/submissions/{form.GetProperty("id").GetGuid()}", new { customFields = invalid }, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, update.StatusCode);
        }
    }

    [Fact]
    public async Task SubmissionForm_LimitsThePermissionListToTheColumnLength()
    {
        var limit = $"{new string('a', 49)}, {new string('b', 49)}";
        var (status, form) = await PostAsync("/api/admin/submissions", Form(permission: limit));
        var (over, _) = await PostAsync("/api/admin/submissions", Form(permission: limit + "b"));
        using var update = await _client.PutAsJsonAsync($"/api/admin/submissions/{form.GetProperty("id").GetGuid()}", new { permission = limit + "b" }, Ct);

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (status, over, update.StatusCode));
    }

    [Fact]
    public async Task Subscribe_LongFormName_StoresATrimmedActor()
    {
        var (_, form) = await PostAsync("/api/admin/submissions", Form(name: new string('f', 200)));
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/submission/{form.GetProperty("id").GetGuid()}/subscribe") { Content = JsonContent.Create(new { email = Email(), consent = "true" }) };
        request.Headers.Add("Origin", "https://example.com");
        using var response = await _client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var scope = app.Services.CreateScope();
        var bucket = form.GetProperty("bucket").GetString();
        var entry = await scope.ServiceProvider.GetRequiredService<Beacon.Storage.BeaconDbContext>().ConsentAuditEntries.SingleAsync(e => e.Bucket == bucket && e.Kind == AuditKind.ConsentChange, Ct);
        Assert.Equal("form:" + new string('f', 95), entry.ActorId);
    }

    private async Task<HttpResponseMessage> SubscribeAsync(Guid form, HttpContent content)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/submission/{form}/subscribe") { Content = content };
        request.Headers.Add("Origin", "https://example.com");
        return await _client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task Subscribe_RateLimitAppliesBeforeTheBodyIsRead()
    {
        var (_, form) = await PostAsync("/api/admin/submissions", new { name = "Signup", bucket = Bucket(), permission = "newsletter", allowedOrigins = new[] { "https://example.com" }, disableRedirects = true, rateLimitPerMinute = 1 });
        var id = form.GetProperty("id").GetGuid();
        static StringContent Invalid() => new("{", Encoding.UTF8, "application/json");

        using var first = await SubscribeAsync(id, Invalid());
        using var second = await SubscribeAsync(id, Invalid());

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.TooManyRequests), (first.StatusCode, second.StatusCode));
        Assert.Equal("60", second.Headers.RetryAfter?.ToString());
    }

    [Fact]
    public async Task Subscribe_LongWebsite_IsIgnoredWithoutHoneypot()
    {
        var (_, form) = await PostAsync("/api/admin/submissions", new { name = "Signup", bucket = Bucket(), permission = "newsletter", allowedOrigins = new[] { "https://example.com" }, disableRedirects = true, honeypotEnabled = false });

        using var response = await SubscribeAsync(form.GetProperty("id").GetGuid(), JsonContent.Create(new { email = Email(), consent = "true", website = new string('w', 300) }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("https://example.com/\r\nX: y", "https://example.com/form")]
    [InlineData("https://example.com/\ny", "https://example.com/form")]
    [InlineData("https://example.com/caf\u00e9", "https://example.com/form")]
    [InlineData("https://example.com/a b", "https://example.com/a b")]
    [InlineData("https://example.com/caf%C3%A9", "https://example.com/caf%C3%A9")]
    public async Task Subscribe_RedirectWithUnsafeCharacters_UsesTheFormRedirect(string posted, string expected)
    {
        var (_, form) = await PostAsync("/api/admin/submissions", new { name = "Signup", bucket = Bucket(), permission = "newsletter", allowedOrigins = new[] { "https://example.com" }, redirectSuccess = "https://example.com/form", redirectFormPost = true, disableRedirects = false });

        using var response = await SubscribeAsync(form.GetProperty("id").GetGuid(), new FormUrlEncodedContent(new Dictionary<string, string> { ["email"] = Email(), ["consent"] = "true", ["redirect_success"] = posted }));

        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal(expected, Assert.Single(response.Headers.NonValidated["Location"]));
    }

    [Theory]
    [InlineData("_all", HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData("buckets:read", HttpStatusCode.Forbidden, HttpStatusCode.OK)]
    [InlineData("consent:read", HttpStatusCode.Forbidden, HttpStatusCode.Forbidden)]
    [InlineData("_none", HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized)]
    public async Task NamedKey_ReachesRoutesOfItsScope(string permission, HttpStatusCode settings, HttpStatusCode buckets)
    {
        var (status, key) = await PostAsync("/api/admin/api-keys", new { name = Bucket(), permissions = new[] { permission } });
        Assert.Equal(HttpStatusCode.OK, status);
        using var client = app.Client(authenticated: false);
        client.DefaultRequestHeaders.Add("X-Api-Key", key.GetProperty("apiKey").GetString());

        using var settingsResponse = await client.GetAsync("/api/admin/settings", Ct);
        using var bucketsResponse = await client.GetAsync("/api/admin/buckets", Ct);

        Assert.Equal((settings, buckets), (settingsResponse.StatusCode, bucketsResponse.StatusCode));
    }

    [Fact]
    public async Task EmailQueue_StatusShowsThePause_AndResumeEndsIt()
    {
        using (var scope = app.Services.CreateScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<Beacon.Storage.EmailQueueRepository>();
            var entry = new Beacon.Core.Models.EmailQueueEntry { Bucket = "b", EncryptedEmail = "x", EmailHash = "h", Permission = "p", Language = "en", ConfirmationToken = Guid.NewGuid().ToString("N"), ConfirmationUrl = "https://example.com", ExpiresAt = DateTime.UtcNow.AddDays(1) };
            await queue.EnqueueAsync(entry);
            await queue.RecordServerErrorAsync(entry.Id, "HTTP 401", 1);
        }

        using var paused = JsonDocument.Parse(await _client.GetStringAsync("/api/admin/email-queue/status", Ct));
        Assert.True(paused.RootElement.GetProperty("paused").GetBoolean());
        Assert.Equal("HTTP 401", paused.RootElement.GetProperty("lastError").GetString());

        for (var i = 0; i < 2; i++)
        {
            using var resumed = await _client.PostAsync("/api/admin/email-queue/resume", null, Ct);
            Assert.Equal(HttpStatusCode.NoContent, resumed.StatusCode);
        }
        using var status = JsonDocument.Parse(await _client.GetStringAsync("/api/admin/email-queue/status", Ct));
        Assert.False(status.RootElement.GetProperty("paused").GetBoolean());
    }

    [Fact]
    public async Task EventStream_OverTheLimit_Returns503()
    {
        var notifications = app.Services.GetRequiredService<Beacon.Core.Services.AdminNotificationService>();
        var opened = 0;
        while (notifications.TryOpenStream()) opened++;
        try
        {
            using var response = await _client.GetAsync("/api/admin/events", Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.NotNull(response.Headers.RetryAfter);
        }
        finally
        {
            while (opened-- > 0) notifications.CloseStream();
        }

        using var accepted = await _client.GetAsync("/api/admin/events", HttpCompletionOption.ResponseHeadersRead, Ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Theory]
    [InlineData("/openapi")]
    [InlineData("/openapi/")]
    public async Task OpenApiPage_IsServedWithAndWithoutTrailingSlash(string path)
    {
        using var response = await _client.GetAsync(path, Ct);
        Assert.Equal((HttpStatusCode.OK, "text/html"), (response.StatusCode, response.Content.Headers.ContentType?.MediaType));
    }

    [Fact]
    public async Task LogoutPage_RevokesTheSession()
    {
        using var anonymous = app.Client(authenticated: false);
        using var login = await anonymous.PostAsJsonAsync("/api/admin/auth", new { apiKey = BeaconApp.ApiKey }, Ct);
        var cookie = login.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        async Task<HttpResponseMessage> Get(string path)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", cookie);
            return await anonymous.SendAsync(request, Ct);
        }

        using var before = await Get("/api/admin/buckets");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        using var page = await Get("/admin/logout");
        Assert.Equal((HttpStatusCode.OK, "text/html"), (page.StatusCode, page.Content.Headers.ContentType?.MediaType));
        Assert.Contains(page.Headers.GetValues("Set-Cookie"), c => c.StartsWith(cookie.Split('=')[0] + "=;", StringComparison.Ordinal));
        using var after = await Get("/api/admin/buckets");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task SignInProviders_ExposeOnlySlugAndName()
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Beacon.Storage.BeaconDbContext>();
        var providers = new[] { true, false }.Select(enabled => new OidcProvider { Slug = $"p{Guid.NewGuid():N}"[..12], Name = "Provider", Authority = "https://idp.example.com", ClientId = "id", EncryptedClientSecret = "", IsEnabled = enabled }).ToArray();
        db.OidcProviders.AddRange(providers);
        await db.SaveChangesAsync(Ct);
        try
        {
            using var anonymous = app.Client(authenticated: false);
            var listed = await anonymous.GetFromJsonAsync<JsonElement>("/api/admin/auth/providers", Ct);
            var provider = Assert.Single(listed.EnumerateArray());
            Assert.Equal(["slug", "name"], provider.EnumerateObject().Select(p => p.Name));
            Assert.Equal(providers[0].Slug, provider.GetProperty("slug").GetString());
        }
        finally
        {
            db.OidcProviders.RemoveRange(providers);
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }

    public static TheoryData<string, string, string> InvalidRequestBodies()
    {
        const string contact = """{"bucket":"b1","email":"a@example.com","permission":"p1"}""";
        const string consent = """{"bucket":"b1","email":"a@example.com","permission":"p1","status":"opted_in"}""";
        const string token = """{"bucket":"b1","email":"a@example.com","permissions":{"p1":true}}""";
        const string suppression = """{"email":"a@example.com","suppressed":true}""";
        var requests = new Dictionary<Type, (string Path, string Item, string Wrapper)>
        {
            [typeof(Beacon.Api.CheckConsentRequest)] = ("/api/consent/check", contact, "$"),
            [typeof(Beacon.Api.CheckConsentBatchRequest)] = ("/api/consent/check/batch", $$"""{"items":[{{contact}}]}""", "$"),
            [typeof(Beacon.Api.OverrideConsentRequest)] = ("/api/consent/override", consent, "$"),
            [typeof(Beacon.Api.OverrideConsentBatchRequest)] = ("/api/consent/override/batch", $$"""{"items":[{{consent}}]}""", "$"),
            [typeof(Beacon.Api.SetSuppressionsRequest)] = ("/api/suppressions", $$"""{"items":[{{suppression}}]}""", "$"),
            [typeof(Beacon.Api.SuppressionItem)] = ("/api/suppressions", suppression, """{"items":[$]}"""),
            [typeof(Beacon.Api.GenerateTokenRequest)] = ("/api/tokens/generate", token, "[$]"),
            [typeof(Beacon.Api.SubmissionSubscribeRequest)] = ("subscribe", """{"email":"a@example.com"}""", "$"),
        };

        var annotated = typeof(Program).Assembly.GetTypes()
            .Where(t => !t.Name.EndsWith("Response", StringComparison.Ordinal) && !t.Name.EndsWith("Result", StringComparison.Ordinal))
            .Select(t => (Type: t, Rules: t.GetProperties().SelectMany(p => p.GetCustomAttributes(typeof(ValidationAttribute), true).Cast<ValidationAttribute>().Select(rule => (Property: p, Rule: rule))).ToList()))
            .Where(t => t.Rules.Count > 0).ToList();
        Assert.Equal(requests.Keys.Select(t => t.Name).Order(), annotated.Select(t => t.Type.Name).Order());

        var data = new TheoryData<string, string, string>();
        foreach (var (type, (path, item, wrapper)) in requests)
            data.Add($"{type.Name} valid", path, wrapper.Replace("$", item));
        foreach (var (type, rules) in annotated)
            foreach (var (property, rule) in rules)
            {
                var (path, item, wrapper) = requests[type];
                var name = JsonNamingPolicy.CamelCase.ConvertName(property.Name);
                foreach (var value in Invalid(rule, property.PropertyType, JsonNode.Parse(item)![name]))
                {
                    var body = JsonNode.Parse(item)!.AsObject();
                    body.Remove(name);
                    if (value is not null) body[name] = value;
                    data.Add($"{type.Name}.{property.Name} {rule.GetType().Name}", path, wrapper.Replace("$", body.ToJsonString()));
                }
            }
        return data;

        static IEnumerable<JsonNode?> Invalid(ValidationAttribute rule, Type type, JsonNode? valid) => rule switch
        {
            RequiredAttribute => [null],
            MaxLengthAttribute max when type == typeof(string) => [new string('a', max.Length + 1)],
            MaxLengthAttribute max => [new JsonObject(Enumerable.Range(0, max.Length + 1).Select(i => KeyValuePair.Create($"k{i}", type == typeof(Dictionary<string, bool>) ? (JsonNode?)true : "v")))],
            LengthAttribute length => [new JsonArray(), new JsonArray([.. Enumerable.Range(0, length.MaximumLength + 1).Select(_ => valid![0]!.DeepClone())])],
            RangeAttribute range => [(int)range.Minimum - 1, (int)range.Maximum + 1],
            RegularExpressionAttribute or EmailAddressAttribute or AllowedValuesAttribute => ["not valid!"],
            _ => throw new NotSupportedException(rule.GetType().Name)
        };
    }

    [Theory]
    [MemberData(nameof(InvalidRequestBodies))]
    public async Task AnnotatedRequestLimit_IsEnforced(string rule, string path, string body)
    {
        if (path == "subscribe")
        {
            using var created = await _client.PostAsJsonAsync("/api/admin/submissions", new { name = "limits", bucket = Bucket(), permission = "newsletter", allowedOrigins = new[] { "https://example.com" }, disableRedirects = true, consentRequired = false }, Ct);
            path = $"/api/submission/{(await created.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetString()}/subscribe";
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("Origin", "https://example.com");
        using var response = await _client.SendAsync(request, Ct);
        var accepted = rule.EndsWith(" valid", StringComparison.Ordinal) || rule == "SubmissionSubscribeRequest.Name MaxLengthAttribute";
        Assert.Equal((rule, accepted ? HttpStatusCode.OK : HttpStatusCode.BadRequest), (rule, response.StatusCode));
    }

    [Fact]
    public async Task ContactReads_AboveTheSortLimit_StillSearch()
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Beacon.Storage.BeaconDbContext>();
        await db.Database.ExecuteSqlRawAsync("""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 50001)
                INSERT INTO ConsentRecords (Id, Bucket, EmailHash, Permission, Status, Source, ChangedAt)
                SELECT printf('%08X-0000-0000-0000-000000000000', i), 'bulk', printf('%064x', i), 'newsletter', 1, 0, '2026-01-01 00:00:00' FROM n
                """, Ct);

        try
        {
            using var export = await _client.PostAsJsonAsync("/api/admin/identities/export", new { format = "csv" }, Ct);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, export.StatusCode);

            foreach (var path in new[] { "identities?sortBy=email", "buckets/bulk/records?sortBy=name" })
            {
                using var response = await _client.GetAsync($"/api/admin/{path}", Ct);
                Assert.Equal((path, HttpStatusCode.UnprocessableEntity), (path, response.StatusCode));
                var body = await response.Content.ReadAsStringAsync(Ct);
                Assert.Contains("too_many_rows", body);
                Assert.Contains("50000", body);
            }

            var needle = $"zoe.{Guid.NewGuid():N}@example.com";
            var token = await PostAsync("/api/tokens/generate", new[] { new { bucket = "bulk", email = needle, name = "Zoe Needle", permissions = new Dictionary<string, bool> { ["newsletter"] = true } } });
            Assert.Equal(HttpStatusCode.OK, token.Status);
            foreach (var search in new[] { needle, needle.ToUpperInvariant(), needle[..20], "zoe need", "zoe.*" })
                foreach (var path in new[] { "identities?sortBy=email&searchType=any&", "identities?searchType=any&", "buckets/bulk/records?searchType=any&", "audit?" })
                {
                    var found = await _client.GetFromJsonAsync<JsonElement>($"/api/admin/{path}search={Uri.EscapeDataString(search)}", Ct);
                    Assert.Equal((path, search, 1), (path, search, found.GetProperty("total").GetInt32()));
                    Assert.Equal((needle, "Zoe Needle"), (found.GetProperty("records")[0].GetProperty("email").GetString(), found.GetProperty("records")[0].GetProperty("name").GetString()));
                }

            foreach (var path in new[] { "identities", "identities?search=00000000&searchType=any", "buckets/bulk/records", "audit?actor=ann", "audit?emailSearch=zoe" })
            {
                using var response = await _client.GetAsync($"/api/admin/{path}", Ct);
                Assert.Equal((path, HttpStatusCode.OK), (path, response.StatusCode));
            }

            await db.ConsentRecords.OrderBy(r => r.EmailHash).Take(5000).ExecuteDeleteAsync(Ct);
            foreach (var path in new[] { "identities?sortBy=email", "identities?search=0*&searchType=id", "buckets/bulk/records?sortBy=name", "audit?search=ann" })
            {
                using var response = await _client.GetAsync($"/api/admin/{path}", Ct);
                Assert.Equal((path, HttpStatusCode.OK), (path, response.StatusCode));
            }
        }
        finally
        {
            await db.ConsentRecords.Where(r => r.Bucket == "bulk").ExecuteDeleteAsync(CancellationToken.None);
        }
    }
}

[Collection(nameof(BeaconAppCollection))]
public sealed class ApiRateLimitTests(BeaconApp app) : IClassFixture<BeaconApp>
{
    [Fact]
    public async Task Records_ExceedingRecordsBudget_Returns429WithRetryAfter()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = app.Client();
        HttpResponseMessage? limited = null;
        // Records budget: 120 requests per minute (Program.cs).
        for (var i = 0; i < 122 && limited is null; i++)
        {
            var response = await client.GetAsync("/api/bucket/crm/records", ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) limited = response;
            else response.Dispose();
        }

        Assert.NotNull(limited);
        using (limited)
        {
            Assert.True(limited.Headers.RetryAfter is not null, "Retry-After header is missing");
            Assert.Equal("rate_limited", (await limited.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("errors")[0].GetProperty("code").GetString());
        }
    }
}
