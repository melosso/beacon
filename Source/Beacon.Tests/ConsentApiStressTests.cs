using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Beacon.Core.Models;
using Beacon.Core.Security;
using Beacon.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Beacon.Tests;

/// <summary>Production pipeline of Beacon on a SQLite file seeded with <c>BEACON_STRESS_ROWS</c> consent records: three permissions per contact.</summary>
public sealed class StressApp : IAsyncLifetime
{
    public const string Bucket = "stress";
    public static readonly string[] Permissions = ["newsletter", "offers", "events"];
    public static readonly int Rows = int.TryParse(Environment.GetEnvironmentVariable("BEACON_STRESS_ROWS"), out var n) ? n : 30_000;
    public static int Contacts => Rows / Permissions.Length;

    public BeaconApp App { get; } = new();

    public static string Email(int i) => $"c{i}@stress.example";

    public async ValueTask InitializeAsync()
    {
        using var scope = App.Services.CreateScope();
        var hasher = scope.ServiceProvider.GetRequiredService<EmailHasher>();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        var changedAt = DateTime.UtcNow.AddDays(-30);
        var sw = Stopwatch.StartNew();
        for (var start = 0; start < Contacts; start += 10_000)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            for (var i = start; i < Math.Min(start + 10_000, Contacts); i++)
            {
                var hash = hasher.Hash(Email(i));
                for (var p = 0; p < Permissions.Length; p++)
                {
                    db.ConsentRecords.Add(new ConsentRecord
                    {
                        Id = Guid.NewGuid(),
                        Bucket = Bucket,
                        EmailHash = hash,
                        Permission = Permissions[p],
                        Status = (i + p) % 4 == 0 ? ConsentStatus.OptedOut : ConsentStatus.OptedIn,
                        Source = ConsentSource.Api,
                        ChangedAt = changedAt.AddSeconds(i)
                    });
                }
            }
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            db.ChangeTracker.Clear();
        }
        TestContext.Current.SendDiagnosticMessage($"Seeded {Contacts * Permissions.Length} records in {sw.Elapsed.TotalSeconds:F0} s");
    }

    public ValueTask DisposeAsync()
    {
        App.Dispose();
        return ValueTask.CompletedTask;
    }
}

[Trait("Category", "Stress")]
[Collection(nameof(BeaconAppCollection))]
public sealed class ConsentApiStressTests(StressApp stress) : IClassFixture<StressApp>
{
    private const int BatchSize = 1000;
    private const int Iterations = 5;
    private readonly HttpClient _client = stress.App.Client();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Item(int contact, int permission, string? status = null) => status is null
        ? new { bucket = StressApp.Bucket, email = StressApp.Email(contact), permission = StressApp.Permissions[permission] }
        : new { bucket = StressApp.Bucket, email = StressApp.Email(contact), permission = StressApp.Permissions[permission], status };

    // Distinct contacts per call: no read is served from a previous call.
    private static object[] Batch(int offset, string? status = null) =>
        Enumerable.Range(0, BatchSize).Select(i => Item((offset + i * 7) % StressApp.Contacts, i % StressApp.Permissions.Length, status)).ToArray();

    private static void Report(string name, List<double> ms) =>
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{name} @ {StressApp.Rows} rows: median {ms.Order().ElementAt(ms.Count / 2):F0} ms, p95 {ms.Order().ElementAt(ms.Count * 95 / 100):F0} ms, max {ms.Max():F0} ms, n={ms.Count}");

    private async Task<(double Ms, JsonElement Body)> TimedPostAsync(string path, object body)
    {
        var sw = Stopwatch.StartNew();
        using var response = await _client.PostAsJsonAsync(path, body, Ct);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        sw.Stop();
        Assert.True(response.StatusCode == HttpStatusCode.OK, json.ToString());
        return (sw.Elapsed.TotalMilliseconds, json);
    }

    [Fact]
    public async Task CheckBatch()
    {
        var ms = new List<double>();
        for (var run = 0; run < Iterations; run++)
        {
            var offset = run * BatchSize * 7 + 1;
            var (elapsed, body) = await TimedPostAsync("/api/consent/check/batch", new { items = Batch(offset) });
            var results = body.GetProperty("results");
            Assert.Equal(BatchSize, results.GetArrayLength());
            // Seed rule: (contact + permission) % 4 == 0 is opted out.
            for (var i = 0; i < BatchSize; i++)
            {
                var expected = ((offset + i * 7) % StressApp.Contacts + i % StressApp.Permissions.Length) % 4 == 0 ? "opted_out" : "opted_in";
                Assert.Equal(expected, results[i].GetProperty("status").GetString());
            }
            ms.Add(elapsed);
        }
        Report("check/batch x1000", ms);
    }

    [Fact]
    public async Task OverrideBatch()
    {
        var ms = new List<double>();
        for (var run = 0; run < Iterations; run++)
        {
            var (elapsed, body) = await TimedPostAsync("/api/consent/override/batch", new { items = Batch(run * BatchSize * 7 + 3, run % 2 == 0 ? "opted_out" : "opted_in") });
            Assert.Equal(BatchSize, body.GetProperty("updatedConsents").GetInt32());
            ms.Add(elapsed);
        }
        Report("override/batch x1000", ms);
    }

    [Fact]
    public async Task RecordsPaging()
    {
        var ms = new List<double>();
        string? after = null;
        for (var page = 0; page < Iterations; page++)
        {
            var sw = Stopwatch.StartNew();
            var body = await _client.GetFromJsonAsync<JsonElement>($"/api/bucket/{StressApp.Bucket}/records?limit={BatchSize}{(after is null ? "" : $"&after={after}")}", Ct);
            ms.Add(sw.Elapsed.TotalMilliseconds);
            Assert.Equal(BatchSize, body.GetProperty("records").GetArrayLength());
            after = body.GetProperty("next").GetString();
            Assert.NotNull(after);
        }
        Report("records page x1000", ms);
    }

    [Fact]
    public async Task Optimize()
    {
        var (elapsed, body) = await TimedPostAsync("/api/admin/database/optimize", new { });
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"optimize @ {StressApp.Rows} rows: {elapsed:F0} ms, {body.GetProperty("sizeBefore").GetInt64() / 1048576} MB to {body.GetProperty("sizeAfter").GetInt64() / 1048576} MB");
    }

    [Fact]
    public async Task CheckDuringOverrideBatch()
    {
        using var reader = stress.App.Client();
        var write = TimedPostAsync("/api/consent/override/batch", new { items = Batch(5, "opted_out") });
        var ms = new List<double>();
        // Paced: the global rate limit allows 1500 requests per minute.
        while (!write.IsCompleted && ms.Count < 500)
        {
            await Task.Delay(20, Ct);
            var sw = Stopwatch.StartNew();
            using var response = await reader.PostAsJsonAsync("/api/consent/check", Item(ms.Count + 11, 0), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            ms.Add(sw.Elapsed.TotalMilliseconds);
        }
        await write;
        Assert.NotEmpty(ms);
        Report($"single check during override batch ({ms.Count} checks)", ms);
    }
}
