using Beacon.Core.Models;
using Beacon.Core.Services;
using Beacon.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.MsSql;
using Testcontainers.MySql;
using Testcontainers.PostgreSql;
using Xunit;

namespace Beacon.Tests;

/// <summary>
/// Abstract base — shared test logic executed against every database provider.
/// Concrete subclasses supply the provider-specific DbContext.
/// </summary>
public abstract class DatabaseProviderTests
{
    protected abstract BeaconDbContext CreateDbContext();

    private static ConsentRecord MakeRecord(
        string bucket, string hash, string perm, ConsentStatus status,
        string? encEmail = null, string? encName = null) => new()
    {
        Id = Guid.NewGuid(),
        Bucket = bucket,
        EmailHash = hash,
        Permission = perm,
        Status = status,
        Source = ConsentSource.Api,
        ChangedAt = DateTime.UtcNow,
        EncryptedEmail = encEmail,
        EncryptedName = encName
    };

    [Fact]
    public void DatabaseMigrator_Initialize_DoesNotThrow()
    {
        using var db = CreateDbContext();
        // Non-SQLite providers return after EnsureCreated; SQLite runs the full migrator.
        DatabaseMigrator.Initialize(db);
    }

    [Fact]
    public async Task ContactSearch_SupportsEveryListSizeOnEveryProvider()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = CreateDbContext();
        DatabaseMigrator.Initialize(db);
        var repo = new ConsentRepository(db);
        var bucket = $"scan-{Guid.NewGuid():N}"[..20];
        string[] stored = [.. Enumerable.Range(0, 3).Select(_ => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)))];
        foreach (var hash in stored)
            await repo.UpsertAsync(MakeRecord(bucket, hash, "newsletter", ConsentStatus.OptedIn, "email", "name"));
        await repo.AddConfigurationAuditAsync(bucket, "updated", null, "Anna", ct);

        var streamed = await repo.StreamIdentitiesAsync(bucket, "id", "asc", ct).ToListAsync(ct);
        Assert.Equal(stored.Order(StringComparer.Ordinal), streamed.Select(i => i.EmailHash));
        Assert.All(streamed, i => Assert.Equal(("email", "name", 1), (i.EncryptedEmail, i.EncryptedName, i.BucketCount)));
        Assert.Equal(3, (await repo.GetIdentitiesAsync(1, 10, search: stored[0], ct: ct)).Records.Count(i => i.EmailHash == stored[0]) + 2);
        Assert.Equal(stored, (await repo.GetBucketRecordsByHashesAsync(bucket, stored, ct)).Select(r => r.EmailHash));

        foreach (var size in new[] { ConsentRepository.MaxHashesPerQuery, ConsentRepository.MaxHashesPerQuery + 1 })
        {
            string[] hashes = [.. stored, .. Enumerable.Range(0, size - stored.Length).Select(i => i.ToString("x64"))];
            Assert.Equal(3, (await repo.GetIdentitiesByHashesAsync(hashes, 1, 10, ct: ct)).Total);
            Assert.Equal(3, (await repo.GetAuditAsync(bucket, null, 1, 10, ct, hashes)).Total);
            Assert.Equal(3, (await repo.GetAuditAsync(bucket, null, 1, 10, ct, hashes, actorSearch: "none")).Total);
            var withActor = await repo.GetAuditAsync(bucket, null, 1, 2, ct, hashes, actorSearch: "ann");
            Assert.Equal((4, 2), (withActor.Total, withActor.Records.Count));
            Assert.Equal("updated", withActor.Records[0].Action);
        }
    }

    [Fact]
    public async Task SystemConfiguration_FirstSaveAndUpdate_Persist()
    {
        await using (var db = CreateDbContext())
            DatabaseMigrator.Initialize(db);
        await using var provider = new ServiceCollection().AddScoped(_ => CreateDbContext()).BuildServiceProvider();
        var service = new SystemConfigurationService(provider.GetRequiredService<IServiceScopeFactory>(), new SystemConfig());

        foreach (var footer in new[] { "first", "second" })
        {
            await service.SaveAsync(new SystemConfig { LoginFooter = footer });
            await using var db = CreateDbContext();
            Assert.Contains(footer, (await db.SystemConfigurations.SingleAsync(c => c.Id == 1, TestContext.Current.CancellationToken)).Configuration);
        }
    }

    [Fact]
    public async Task Cli_AccountsRoundTrip()
    {
        await using var db = CreateDbContext();
        DatabaseMigrator.Initialize(db);
        var name = $"cli-{Guid.NewGuid():N}"[..20];
        var output = new StringWriter();
        var error = new StringWriter();

        Assert.Equal(0, await Beacon.Cli.BeaconCli.RunAsync(db, ["accounts", "create", name, "user"], new StringReader("correct-horse-battery"), output, error, TestContext.Current.CancellationToken));
        Assert.Equal(0, await Beacon.Cli.BeaconCli.RunAsync(db, ["accounts", "disable", name], TextReader.Null, output, error, TestContext.Current.CancellationToken));
        Assert.Equal(0, await Beacon.Cli.BeaconCli.RunAsync(db, ["accounts", "list"], TextReader.Null, output, error, TestContext.Current.CancellationToken));
        Assert.Equal(0, await Beacon.Cli.BeaconCli.RunAsync(db, ["accounts", "delete", name], TextReader.Null, output, error, TestContext.Current.CancellationToken));

        Assert.Contains($"{name}", output.ToString());
        Assert.Equal("", error.ToString());
        Assert.False(await db.Users.AnyAsync(u => u.Username == name, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OidcClaim_TwoInstancesRacing_ExactlyOneWins()
    {
        await using (var db = CreateDbContext())
            DatabaseMigrator.Initialize(db);

        for (var round = 0; round < 10; round++)
        {
            var state = Guid.NewGuid().ToString("N");
            await using (var db = CreateDbContext())
            {
                db.OidcPendingFlows.Add(new OidcPendingFlow
                {
                    State = state, ProviderId = Guid.NewGuid(), Verifier = "v", Nonce = "n", RedirectUri = "https://beacon.example.test/cb",
                    ExpiresAt = DateTime.UtcNow.AddMinutes(5)
                });
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            await using var a = CreateDbContext();
            await using var b = CreateDbContext();
            var results = a.Database.IsSqlite()
                ? [await Beacon.Security.OidcFlow.ClaimAsync(a, state), await Beacon.Security.OidcFlow.ClaimAsync(b, state)]
                : await Task.WhenAll(Beacon.Security.OidcFlow.ClaimAsync(a, state), Beacon.Security.OidcFlow.ClaimAsync(b, state));

            Assert.Single(results, r => r is not null);
        }
    }

    [Fact]
    public async Task DatabaseMigrator_RestoresMissingTableAndColumn()
    {
        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            var users = db.Model.FindEntityType(typeof(User))!.GetTableName();
            var providers = db.Model.FindEntityType(typeof(OidcProvider))!.GetTableName();
            var sql = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE {sql.DelimitIdentifier(providers!)}", TestContext.Current.CancellationToken);
            var onTable = db.Database.ProviderName!.Contains("SqlServer") || db.Database.ProviderName.Contains("MySQL", StringComparison.OrdinalIgnoreCase) ? $" ON {sql.DelimitIdentifier(users!)}" : "";
            await db.Database.ExecuteSqlRawAsync($"DROP INDEX {sql.DelimitIdentifier("IX_Users_Email")}{onTable}", TestContext.Current.CancellationToken);
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {sql.DelimitIdentifier(users!)} DROP COLUMN {sql.DelimitIdentifier("Email")}", TestContext.Current.CancellationToken);
#pragma warning restore EF1002
        }

        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            var id = Guid.NewGuid().ToString("N")[..8];
            db.OidcProviders.Add(new OidcProvider { Slug = $"p-{id}", Name = "P", Authority = "https://idp.example.test", ClientId = "c" });
            db.Users.Add(new User
            {
                Id = Guid.NewGuid(), Username = $"u-{id}", PasswordHash = "h", Salt = "s",
                ApiKeyHash = id + new string('0', 56), CreatedAt = DateTime.UtcNow, Email = $"{id}@example.com"
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var db = CreateDbContext())
        {
            Assert.True(await db.OidcProviders.AnyAsync(TestContext.Current.CancellationToken));
            Assert.True(await db.Users.AnyAsync(u => u.Email != null, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task DatabaseMigrator_UpgradesPreSurveySchema()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            var sql = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
            string Table<T>() => sql.DelimitIdentifier(db.Model.FindEntityType(typeof(T))!.GetTableName()!);
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE {Table<SurveyResponse>()}", ct);
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE {Table<PendingWebhook>()}", ct);
            foreach (var column in new[] { "Kind", "ParentId" })
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {Table<ConsentAuditEntry>()} DROP COLUMN {sql.DelimitIdentifier(column)}", ct);
            await db.Database.ExecuteSqlRawAsync($"ALTER TABLE {Table<BucketOptions>()} DROP COLUMN {sql.DelimitIdentifier("SurveyConfig")}", ct);
#pragma warning restore EF1002
        }

        var bucket = $"upgrade-{Guid.NewGuid():N}"[..20];
        var optOut = new ConsentAuditEntry
        {
            Id = Guid.NewGuid(), Bucket = bucket, EmailHash = new string('b', 64), Permission = "newsletter",
            OldStatus = ConsentStatus.OptedIn, NewStatus = ConsentStatus.OptedOut, Source = ConsentSource.Url, ChangedAt = DateTime.UtcNow
        };
        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            db.BucketOptions.Add(new BucketOptions { Bucket = bucket, SurveyConfig = "[]" });
            db.ConsentAuditEntries.Add(optOut);
            db.ConsentAuditEntries.Add(new ConsentAuditEntry
            {
                Id = Guid.NewGuid(), Kind = AuditKind.Feedback, ParentId = optOut.Id, Bucket = bucket, EmailHash = optOut.EmailHash,
                Permission = optOut.Permission, NewStatus = ConsentStatus.OptedOut, Source = ConsentSource.Url, ChangedAt = DateTime.UtcNow
            });
            db.SurveyResponses.Add(new SurveyResponse { AuditEntryId = optOut.Id, OfferedAt = DateTime.UtcNow });
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateDbContext())
        {
            Assert.Equal(1, await db.ConsentAuditEntries.CountAsync(e => e.Bucket == bucket && e.Kind == AuditKind.Feedback && e.ParentId == optOut.Id, ct));
            Assert.True(await db.SurveyResponses.AnyAsync(r => r.AuditEntryId == optOut.Id, ct));
            Assert.False(await db.PendingWebhooks.AnyAsync(p => p.Bucket == bucket, ct));
            Assert.Equal("[]", await db.BucketOptions.Where(o => o.Bucket == bucket).Select(o => o.SurveyConfig).SingleAsync(ct));
        }
    }

    [Fact]
    public async Task EmailQueueState_PausesAtTheLimitAndResumesOnce()
    {
        await using var db = CreateDbContext();
        DatabaseMigrator.Initialize(db);
        var queue = new EmailQueueRepository(db);

        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var entry = new EmailQueueEntry { Bucket = "b", EncryptedEmail = "x", EmailHash = "h", Permission = "p", Language = "en", ConfirmationToken = Guid.NewGuid().ToString("N"), ConfirmationUrl = "https://example.com", ExpiresAt = DateTime.UtcNow.AddDays(-1) };
            await queue.EnqueueAsync(entry);
            ids.Add(entry.Id);
        }

        Assert.False(await queue.RecordServerErrorAsync(ids[0], "Timeout", 2));
        Assert.False(await queue.RecordServerErrorAsync(ids[0], "Timeout", 2));
        await queue.ResetServerErrorsAsync();
        Assert.False(await queue.RecordServerErrorAsync(ids[0], "Timeout", 2));
        Assert.True(await queue.RecordServerErrorAsync(ids[1], "HTTP 503", 2));
        Assert.False(await queue.RecordServerErrorAsync(ids[2], "Timeout", 2));
        await queue.PruneExpiredAsync();
        await queue.ResetServerErrorsAsync();

        var paused = await queue.GetStateAsync(TestContext.Current.CancellationToken);
        Assert.Equal((3, true, "Timeout"), (paused.ConsecutiveErrors, paused.PausedAt is not null, paused.LastError));
        Assert.True(await queue.ResumeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3, (await queue.GetPendingBatchAsync()).Count);
        Assert.False(await queue.ResumeAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, (await queue.GetStateAsync(TestContext.Current.CancellationToken)).ConsecutiveErrors);
    }

    // Upgrade path: the table is missing in databases created by an earlier version.
    [Fact]
    public async Task Initialize_CreatesTheEmailQueueStateTable()
    {
        await using var db = CreateDbContext();
        DatabaseMigrator.Initialize(db);
        await db.Database.ExecuteSqlRawAsync(db.Database.ProviderName!.Contains("Npgsql") ? "DROP TABLE \"EmailQueueState\"" : "DROP TABLE EmailQueueState", TestContext.Current.CancellationToken);

        DatabaseMigrator.Initialize(db);

        Assert.Equal(0, (await new EmailQueueRepository(db).GetStateAsync(TestContext.Current.CancellationToken)).ConsecutiveErrors);
    }

    [Fact]
    public async Task GetRecentErrorsAsync_LimitsEachBucketToItsNewestErrors()
    {
        await using var db = CreateDbContext();
        DatabaseMigrator.Initialize(db);
        var repository = new WebhookRepository(db);
        string[] buckets = [$"a{Guid.NewGuid():N}"[..20], $"b{Guid.NewGuid():N}"[..20]];
        foreach (var bucket in buckets)
        {
            await repository.UpsertAsync(new WebhookConfig { Id = Guid.NewGuid(), Bucket = bucket, EncryptedUrl = "", EncryptedMethod = "" });
            for (var i = 0; i < 4; i++)
                await repository.AddErrorAsync(new WebhookDeliveryError { Id = Guid.NewGuid(), Bucket = bucket, ErrorMessage = $"error {i}", OccurredAt = DateTime.UtcNow.AddMinutes(-i) });
        }

        var errors = await repository.GetRecentErrorsAsync(buckets, countPerBucket: 2);

        var byBucket = errors.ToLookup(e => e.Bucket, e => e.ErrorMessage);
        Assert.All(buckets, b => Assert.Equal(["error 0", "error 1"], byBucket[b].Order()));
        Assert.Empty(await repository.GetRecentErrorsAsync([]));
    }

    [Fact]
    public async Task GetBucketDetailsAsync_ReturnsCorrectOptInOutCounts()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var bucket = $"bucket-{id}";

        await using var db = CreateDbContext();
        db.ConsentRecords.AddRange(
            MakeRecord(bucket, "h1", "newsletter", ConsentStatus.OptedIn),
            MakeRecord(bucket, "h2", "newsletter", ConsentStatus.OptedIn),
            MakeRecord(bucket, "h3", "newsletter", ConsentStatus.OptedOut),
            MakeRecord(bucket, "h1", "sms", ConsentStatus.OptedOut));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repo = new ConsentRepository(db);
        var details = await repo.GetBucketDetailsAsync(bucket);

        Assert.Equal(bucket, details.Name);
        Assert.Equal(2, details.Permissions.Count);

        var newsletter = details.Stats.Single(s => s.Permission == "newsletter");
        Assert.Equal(2, newsletter.OptedIn);
        Assert.Equal(1, newsletter.OptedOut);

        var sms = details.Stats.Single(s => s.Permission == "sms");
        Assert.Equal(0, sms.OptedIn);
        Assert.Equal(1, sms.OptedOut);
    }

    [Fact]
    public async Task GetIdentityDetailsAsync_ReturnsBothEncryptedFields_FromSingleLoad()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var hash = $"hash-{id}";

        await using var db = CreateDbContext();
        // EncryptedEmail on one row, EncryptedName on a different row for the same identity.
        db.ConsentRecords.AddRange(
            MakeRecord("bucket-a", hash, "p1", ConsentStatus.OptedIn, encEmail: "enc-email"),
            MakeRecord("bucket-a", hash, "p2", ConsentStatus.OptedIn, encName: "enc-name"));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repo = new ConsentRepository(db);
        var identity = await repo.GetIdentityDetailsAsync(hash);

        Assert.NotNull(identity);
        Assert.Equal(hash, identity.EmailHash);
        Assert.Equal("enc-email", identity.EncryptedEmail);
        Assert.Equal("enc-name", identity.EncryptedName);
        Assert.Single(identity.Subscriptions);
        Assert.Equal("bucket-a", identity.Subscriptions[0].Bucket);
        Assert.Equal(2, identity.Subscriptions[0].Permissions.Count);
    }

    [Fact]
    public async Task GetIdentityDetailsAsync_ReturnsNull_WhenHashNotFound()
    {
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);

        var result = await repo.GetIdentityDetailsAsync("nonexistent-hash-" + Guid.NewGuid());

        Assert.Null(result);
    }

    [Fact]
    public async Task UpsertAsync_ThenGetAsync_RoundTrips()
    {
        var id = Guid.NewGuid().ToString("N")[..8];
        var bucket = $"rt-{id}";

        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);

        var record = MakeRecord(bucket, "hash1", "email", ConsentStatus.OptedIn);
        await repo.UpsertAsync(record);
        db.ChangeTracker.Clear();

        var result = await repo.GetAsync(bucket, "hash1", "email");

        Assert.NotNull(result);
        Assert.Equal(ConsentStatus.OptedIn, result.Status);
    }

    [Fact]
    public async Task GetBucketDetailsAsync_ReturnsEmptyDetails_WhenBucketHasNoRecords()
    {
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);

        var details = await repo.GetBucketDetailsAsync("empty-bucket-" + Guid.NewGuid());

        Assert.Empty(details.Stats);
        Assert.Empty(details.Permissions);
    }

    [Fact]
    public async Task UpsertAsync_PendingOverOptIn_IsRefused()
    {
        var bucket = $"guard-{Guid.NewGuid():N}"[..20];
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);
        await repo.UpsertAsync(MakeRecord(bucket, "h", "email", ConsentStatus.OptedIn));
        db.ChangeTracker.Clear();

        Assert.False(await repo.UpsertAsync(MakeRecord(bucket, "h", "email", ConsentStatus.PendingConfirmation)));
        Assert.False(await repo.UpsertAsync(MakeRecord(bucket, "h", "email", ConsentStatus.OptedOut), insertOnly: true));
        db.ChangeTracker.Clear();
        Assert.Equal(ConsentStatus.OptedIn, (await repo.GetAsync(bucket, "h", "email"))!.Status);
    }

    [Fact]
    public async Task PurgePendingConfirmationAsync_OptsOutAndAnonymises()
    {
        var bucket = $"purge-{Guid.NewGuid():N}"[..20];
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);
        await repo.UpsertAsync(MakeRecord(bucket, "h", "email", ConsentStatus.PendingConfirmation, "enc", "name"));
        db.ChangeTracker.Clear();

        Assert.True(await repo.PurgePendingConfirmationAsync(DateTime.UtcNow.AddMinutes(1), "test", TestContext.Current.CancellationToken) >= 1);
        db.ChangeTracker.Clear();

        var record = await repo.GetAsync(bucket, "h", "email");
        Assert.Equal(ConsentStatus.OptedOut, record!.Status);
        Assert.Null(record.EncryptedEmail);
        Assert.Null(record.EncryptedName);
        Assert.True(await db.ConsentAuditEntries.AnyAsync(a => a.Bucket == bucket && a.NewStatus == ConsentStatus.OptedOut, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnonymiseOptedOutAsync_WipesRecordAndAuditCustomFields()
    {
        var bucket = $"anon-{Guid.NewGuid():N}"[..20];
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);
        var seeded = MakeRecord(bucket, "h", "email", ConsentStatus.OptedOut, "enc", "name");
        seeded.CustomFields = """{"city":"Utrecht"}""";
        await repo.UpsertAsync(seeded);
        db.ChangeTracker.Clear();

        Assert.True(await repo.AnonymiseOptedOutAsync(DateTime.UtcNow.AddMinutes(1), "test", TestContext.Current.CancellationToken) >= 1);
        db.ChangeTracker.Clear();

        var record = await repo.GetAsync(bucket, "h", "email");
        Assert.Equal(ConsentStatus.OptedOut, record!.Status);
        Assert.Null(record.EncryptedName);
        Assert.Null(record.CustomFields);
        Assert.False(await db.ConsentAuditEntries.AnyAsync(a => a.Bucket == bucket && a.CustomFields != null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetBucketsAsync_CountsRecordsAndOptIns()
    {
        var bucket = $"rate-{Guid.NewGuid():N}"[..20];
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);
        await repo.UpsertAsync(MakeRecord(bucket, "h1", "email", ConsentStatus.OptedIn));
        await repo.UpsertAsync(MakeRecord(bucket, "h1", "sms", ConsentStatus.OptedOut));
        await repo.UpsertAsync(MakeRecord(bucket, "h2", "email", ConsentStatus.PendingConfirmation));
        await repo.UpsertAsync(MakeRecord(bucket, "h3", "email", ConsentStatus.OptedIn));
        db.ChangeTracker.Clear();

        var info = (await repo.GetBucketsAsync()).Single(b => b.Name == bucket);

        Assert.Equal(3, info.TotalRecords);
        Assert.Equal(4, info.TotalConsents);
        Assert.Equal(2, info.OptedInConsents);
    }

    [Fact]
    public async Task RecordQueries_ReportPendingPermissions()
    {
        var bucket = $"pend-{Guid.NewGuid():N}"[..20];
        var hash = Guid.NewGuid().ToString("N");
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);
        await repo.UpsertAsync(MakeRecord(bucket, hash, "email", ConsentStatus.PendingConfirmation));
        await repo.UpsertAsync(MakeRecord(bucket, hash, "sms", ConsentStatus.OptedIn));
        db.ChangeTracker.Clear();

        var paged = (await repo.GetBucketRecordsAsync(bucket, 1, 10)).Records.Single();
        var all = (await repo.GetAllBucketRecordsAsync(bucket)).Single();
        var identity = (await repo.GetIdentityDetailsAsync(hash))!.Subscriptions.Single();

        foreach (var (pending, permissions) in new[] { (paged.PendingPermissions, paged.Permissions), (all.PendingPermissions, all.Permissions), (identity.PendingPermissions, identity.Permissions) })
        {
            Assert.Equal(["email"], pending);
            Assert.False(permissions["email"]);
            Assert.True(permissions["sms"]);
        }
    }

    [Fact]
    public async Task GetBucketRecordsPageAsync_ReturnsEveryContactOnceInHashOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var bucket = $"page-{Guid.NewGuid():N}"[..20];
        var hashes = Enumerable.Range(0, 7).Select(_ => Convert.ToHexString(Guid.NewGuid().ToByteArray()).ToLowerInvariant().PadRight(64, '0')).ToList();
        await using var db = CreateDbContext();
        var repo = new ConsentRepository(db);
        foreach (var hash in hashes)
        {
            await repo.UpsertAsync(MakeRecord(bucket, hash, "email", ConsentStatus.OptedIn));
            await repo.UpsertAsync(MakeRecord(bucket, hash, "sms", ConsentStatus.OptedOut));
        }
        db.ChangeTracker.Clear();

        var seen = new List<string>();
        string? after = null;
        do
        {
            var page = await repo.GetBucketRecordsPageAsync(bucket, after, 3, ct);
            Assert.All(page.Records, r => Assert.Equal(2, r.Permissions.Count));
            seen.AddRange(page.Records.Select(r => r.EmailHash));
            after = page.Next;
        } while (after is not null);

        Assert.Equal(hashes.Order(StringComparer.Ordinal), seen);
    }

    [Fact]
    public async Task SurveyResponse_IsUniquePerAuditEntryAndErasedWithIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var bucket = $"survey-{Guid.NewGuid():N}";
        var audit = new ConsentAuditEntry
        {
            Id = Guid.NewGuid(), Bucket = bucket, EmailHash = new string('a', 64), Permission = "newsletter",
            OldStatus = ConsentStatus.OptedIn, NewStatus = ConsentStatus.OptedOut, Source = ConsentSource.Url,
            ChangedAt = DateTime.UtcNow
        };
        SurveyResponse Response(string label) => new()
            { AuditEntryId = audit.Id, OfferedAt = DateTime.UtcNow, ReasonId = Guid.NewGuid(), Label = label, SubmittedAt = DateTime.UtcNow };

        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            db.ConsentAuditEntries.Add(audit);
            db.SurveyResponses.Add(Response("Other"));
            await db.SaveChangesAsync(ct);
        }

        await using (var db = CreateDbContext())
        {
            db.SurveyResponses.Add(Response("Duplicate"));
            var duplicate = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(ct));
            Assert.True(ConsentRepository.IsUniqueConstraintViolation(duplicate));
        }

        await using (var db = CreateDbContext())
        {
            await new ConsentRepository(db).DeleteAuditEntriesByEmailHashAsync(audit.EmailHash, bucket, ct);
            Assert.False(await db.SurveyResponses.AnyAsync(row => row.AuditEntryId == audit.Id, ct));
        }
    }

    [Fact]
    public async Task IsUniqueConstraintViolation_DetectsDuplicateConsentRecord()
    {
        var ct = TestContext.Current.CancellationToken;
        var bucket = $"uniq-{Guid.NewGuid():N}"[..20];
        var hash = Guid.NewGuid().ToString("N");
        await using (var first = CreateDbContext())
        {
            first.ConsentRecords.Add(MakeRecord(bucket, hash, "email", ConsentStatus.OptedIn));
            await first.SaveChangesAsync(ct);
        }

        await using var second = CreateDbContext();
        second.ConsentRecords.Add(MakeRecord(bucket, hash, "email", ConsentStatus.OptedOut));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync(ct));
        Assert.True(ConsentRepository.IsUniqueConstraintViolation(ex));
    }

    [Fact]
    public async Task Suppressions_AreRestoredOnUpgradeAndRoundTrip()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            var table = db.Model.FindEntityType(typeof(Suppression))!.GetTableName();
            var sql = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE {sql.DelimitIdentifier(table!)}", ct);
#pragma warning restore EF1002
        }

        var hash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            var repository = new ConsentRepository(db);
            Assert.Equal([hash], await repository.SetSuppressedAsync([hash, hash], true, ConsentSource.Erasure, "admin", ct));
            Assert.Empty(await repository.SetSuppressedAsync([hash], true, ConsentSource.Api, null, ct));
        }

        await using (var db = CreateDbContext())
        {
            var repository = new ConsentRepository(db);
            Assert.Contains(hash, await repository.GetSuppressedAsync([hash, "other"], ct));
            Assert.Equal([hash], await repository.SetSuppressedAsync([hash], false, ConsentSource.Admin, null, ct));
            Assert.Empty(await repository.GetSuppressedAsync([hash], ct));
        }
    }

    [Fact]
    public async Task Upgrade_SuppressesEmailsErasedBeforeSuppressionsExisted()
    {
        var ct = TestContext.Current.CancellationToken;
        var erased = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var kept = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        ConsentAuditEntry Erasure(string hash) => new()
        {
            Id = Guid.NewGuid(), Bucket = "b", EmailHash = hash, Permission = "news",
            OldStatus = ConsentStatus.OptedIn, NewStatus = ConsentStatus.OptedOut, Source = ConsentSource.Erasure, ChangedAt = DateTime.UtcNow
        };
        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            db.ConsentAuditEntries.AddRange(Erasure(erased), Erasure(kept));
            db.ConsentRecords.Add(MakeRecord("b2", kept, "news", ConsentStatus.OptedIn));
            await db.SaveChangesAsync(ct);
            var table = db.Model.FindEntityType(typeof(Suppression))!.GetTableName();
            var sql = db.GetService<Microsoft.EntityFrameworkCore.Storage.ISqlGenerationHelper>();
#pragma warning disable EF1002
            await db.Database.ExecuteSqlRawAsync($"DROP TABLE {sql.DelimitIdentifier(table!)}", ct);
#pragma warning restore EF1002
        }

        await using (var db = CreateDbContext())
        {
            using (var errors = new CommandErrors(db))
            {
                DatabaseMigrator.Initialize(db);
                Assert.Empty(errors.Messages);
            }
            var suppressed = await new ConsentRepository(db).GetSuppressedAsync([erased, kept], ct);
            Assert.Contains(erased, suppressed);
            Assert.DoesNotContain(kept, suppressed);
            await new ConsentRepository(db).SetSuppressedAsync([erased], false, ConsentSource.Admin, null, ct);
        }

        // The backfill runs once: a lifted suppression stays lifted.
        await using (var db = CreateDbContext())
        {
            DatabaseMigrator.Initialize(db);
            Assert.Empty(await new ConsentRepository(db).GetSuppressedAsync([erased], ct));
        }
    }

    // EF Core writes each failed command to the log, also if the caller handles the exception.
    private sealed class CommandErrors : IObserver<System.Diagnostics.DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly BeaconDbContext _db;
        private readonly List<IDisposable> _subscriptions = [];

        public CommandErrors(BeaconDbContext db)
        {
            _db = db;
            _subscriptions.Add(System.Diagnostics.DiagnosticListener.AllListeners.Subscribe(this));
        }

        public List<string> Messages { get; } = [];

        public void OnNext(System.Diagnostics.DiagnosticListener listener)
        {
            if (listener.Name == DbLoggerCategory.Name) _subscriptions.Add(listener.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> item)
        {
            if (item.Value is Microsoft.EntityFrameworkCore.Diagnostics.CommandErrorEventData error && ReferenceEquals(error.Context, _db))
                Messages.Add(error.Exception.Message);
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose() => _subscriptions.ForEach(s => s.Dispose());
    }

    [Fact]
    public async Task TryMarkUsedAsync_SecondClaim_ReturnsFalse()
    {
        var hash = Guid.NewGuid().ToString("N");
        await using var dbA = CreateDbContext();
        await using var dbB = CreateDbContext();

        Assert.True(await new TokenUsageRepository(dbA).TryMarkUsedAsync(hash, DateTime.UtcNow.AddDays(1)));
        Assert.False(await new TokenUsageRepository(dbB).TryMarkUsedAsync(hash, DateTime.UtcNow.AddDays(1)));
    }

    [Fact]
    public async Task WorkflowTransitionAsync_GuardsFromStatus()
    {
        var ct = TestContext.Current.CancellationToken;
        var task = new WorkflowTask { Id = Guid.NewGuid(), TaskType = WorkflowTaskType.RetentionPurge, Status = WorkflowTaskStatus.PendingApproval, ScheduledAt = DateTime.UtcNow };
        await using var db = CreateDbContext();
        var repo = new WorkflowTaskRepository(db);
        await repo.CreateAsync(task, ct);

        var running = task with { Status = WorkflowTaskStatus.Running };
        Assert.True(await repo.TransitionAsync(WorkflowTaskStatus.PendingApproval, running, ct));
        Assert.False(await repo.TransitionAsync(WorkflowTaskStatus.PendingApproval, running, ct));
    }
}

// ─── SQLite (default provider) ─────────────────────────────────────────────────

public sealed class SqliteDatabaseTests : DatabaseProviderTests, IDisposable
{
    private readonly Microsoft.Data.Sqlite.SqliteConnection _connection = new("DataSource=:memory:");

    public SqliteDatabaseTests()
    {
        _connection.Open();
        using var db = CreateDbContext();
        db.Database.EnsureCreated();
    }

    protected override BeaconDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<BeaconDbContext>().UseSqlite(_connection, Beacon.Storage.StorageConfiguration.SqliteOptions).Options);

    public void Dispose() => _connection.Dispose();
}

// ─── SQL Server ────────────────────────────────────────────────────────────────

public class SqlServerContainerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest").Build();
    public string ConnectionString { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();
        var opts = new DbContextOptionsBuilder<BeaconDbContext>()
            .UseSqlServer(ConnectionString)
            .Options;
        await using var db = new BeaconDbContext(opts);
        await db.Database.EnsureCreatedAsync();
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}

[Trait("Category", "Integration")]
public class SqlServerDatabaseTests : DatabaseProviderTests, IClassFixture<SqlServerContainerFixture>
{
    private readonly SqlServerContainerFixture _fixture;
    public SqlServerDatabaseTests(SqlServerContainerFixture fixture) => _fixture = fixture;

    protected override BeaconDbContext CreateDbContext()
    {
        var opts = new DbContextOptionsBuilder<BeaconDbContext>()
            .UseSqlServer(_fixture.ConnectionString)
            .Options;
        return new BeaconDbContext(opts);
    }
}

// ─── PostgreSQL ────────────────────────────────────────────────────────────────

public class PostgreSqlContainerFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16").Build();
    public string ConnectionString { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ConnectionString = _container.GetConnectionString();
        var opts = new DbContextOptionsBuilder<BeaconDbContext>()
            .UseNpgsql(ConnectionString)
            .Options;
        await using var db = new BeaconDbContext(opts);
        await db.Database.EnsureCreatedAsync();
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}

[Trait("Category", "Integration")]
public class PostgreSqlDatabaseTests : DatabaseProviderTests, IClassFixture<PostgreSqlContainerFixture>
{
    private readonly PostgreSqlContainerFixture _fixture;
    public PostgreSqlDatabaseTests(PostgreSqlContainerFixture fixture) => _fixture = fixture;

    protected override BeaconDbContext CreateDbContext()
    {
        var opts = new DbContextOptionsBuilder<BeaconDbContext>()
            .UseNpgsql(_fixture.ConnectionString)
            .Options;
        return new BeaconDbContext(opts);
    }
}

// ─── MySQL ─────────────────────────────────────────────────────────────────────

public class MySqlContainerFixture : IAsyncLifetime
{
    private readonly MySqlContainer _container = new MySqlBuilder("mysql:8").Build();
    public string? ConnectionString { get; private set; }
    public string? SkipReason { get; private set; }

    public async ValueTask InitializeAsync()
    {
        try
        {
            await _container.StartAsync();
            ConnectionString = _container.GetConnectionString();
            var opts = new DbContextOptionsBuilder<BeaconDbContext>()
                .UseMySQL(ConnectionString)
                .Options;
            await using var db = new BeaconDbContext(opts);
            await db.Database.EnsureCreatedAsync();
        }
        catch (MissingMethodException ex)
        {
            SkipReason = $"MySQL provider incompatible with the current EF Core version: {ex.Message}";
        }
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();
}

[Trait("Category", "Integration")]
public class MySqlDatabaseTests : DatabaseProviderTests, IClassFixture<MySqlContainerFixture>
{
    private readonly MySqlContainerFixture _fixture;
    public MySqlDatabaseTests(MySqlContainerFixture fixture) => _fixture = fixture;

    protected override BeaconDbContext CreateDbContext()
    {
        if (_fixture.SkipReason is not null)
            Assert.Skip(_fixture.SkipReason);

        var opts = new DbContextOptionsBuilder<BeaconDbContext>()
            .UseMySQL(_fixture.ConnectionString!)
            .Options;
        return new BeaconDbContext(opts);
    }
}
