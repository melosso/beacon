using Beacon.Api;
using Beacon.Core.Models;
using Beacon.Core.Security;
using Beacon.Core.Services;
using Beacon.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Beacon.Tests;

public sealed class BucketSearchTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly BeaconDbContext _db;
    private readonly Encryptor _encryptor = new("MDEyMzQ1Njc4OTAxMjM0NTY3ODkwMTIzNDU2Nzg5MDE=");

    public BucketSearchTests()
    {
        _connection.Open();
        _db = new BeaconDbContext(new DbContextOptionsBuilder<BeaconDbContext>().UseSqlite(_connection, Beacon.Storage.StorageConfiguration.SqliteOptions).Options);
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Theory]
    [InlineData("name", "bob", "Bob Ray")]
    [InlineData("name", "jane*", "Jane Doe")]
    [InlineData("email", "bob@", "Bob Ray")]
    [InlineData("any", "bob@", "Bob Ray")]
    [InlineData("any", "bob r", "Bob Ray")]
    public async Task Search_MatchesAcrossPages(string searchType, string search, string expectedName)
    {
        var repository = new ConsentRepository(_db);
        await repository.UpsertAsync(Record("hash-jane", "jane@example.com", "Jane Doe", DateTime.UtcNow));
        await repository.UpsertAsync(Record("hash-bob", "bob@example.com", "Bob Ray", DateTime.UtcNow.AddDays(-1)));

        var result = await AdminEndpoints.ScanContactsAsync(
            "user", "verify", 1, 1, "lastchanged", "desc", search, searchType, repository, _encryptor, TestContext.Current.CancellationToken);

        Assert.Equal(1, result!.Total);
        Assert.Equal(expectedName, Assert.Single(result.Records).Name);
    }

    [Theory]
    [InlineData("lastchanged", "desc", "c,b,a")]
    [InlineData("lastchanged", "asc", "a,b,c")]
    [InlineData("email", "asc", "a,b,c")]
    [InlineData("email", "desc", "c,b,a")]
    [InlineData("name", "asc", "c,a,b")]
    public async Task Scan_PagesInSortOrderWithTheFullTotal(string sortBy, string sortDir, string expected)
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ConsentRepository(_db);
        await repository.UpsertAsync(Record("1", "a@example.com", "Mia", DateTime.UtcNow.AddDays(-3)));
        await repository.UpsertAsync(Record("2", "b@example.com", "", DateTime.UtcNow.AddDays(-2)));
        await repository.UpsertAsync(Record("3", "c@example.com", "Ada", DateTime.UtcNow.AddDays(-1)));

        var order = new List<string>();
        for (var page = 1; page <= 3; page++)
        {
            var result = await AdminEndpoints.ScanContactsAsync("user", null, page, 1, sortBy, sortDir, "example", "email", repository, _encryptor, ct);
            Assert.Equal(3, result!.Total);
            order.Add(Assert.Single(result.Records).Email![..1]);
        }

        Assert.Equal(expected, string.Join(',', order));
        Assert.Empty((await AdminEndpoints.ScanContactsAsync("user", null, int.MaxValue, 100, sortBy, sortDir, "example", "email", repository, _encryptor, ct))!.Records);
    }

    [Fact]
    public async Task Scan_RunsOneAtATimePerUser()
    {
        var ct = TestContext.Current.CancellationToken;
        var repository = new ConsentRepository(_db);
        Task<PagedResult<IdentityInfo>?> Scan(string user, CancellationToken token) =>
            AdminEndpoints.ScanContactsAsync(user, null, 1, 1, null, null, "a", "any", repository, _encryptor, token);

        using (await AdminEndpoints.ContactScans.AcquireAsync("busy", 1, ct))
        {
            await Scan("other", ct);
            using var aborted = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var waiting = Scan("busy", aborted.Token);
            Assert.False(waiting.IsCompleted);
            await aborted.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }

        await Scan("busy", ct);
    }

    [Theory]
    [InlineData("any", "ada", "any")]
    [InlineData("any", "bob@example.com", "any")]
    [InlineData("any", "0123ABCD", "id")]
    [InlineData("name", "0123abcd", "name")]
    [InlineData(null, "0123abcd", null)]
    public void ResolveSearchType_TreatsLongHexadecimalTextAsId(string? searchType, string search, string? expected) =>
        Assert.Equal(expected, AdminEndpoints.ResolveSearchType(searchType, search));

    private ConsentRecord Record(string hash, string email, string name, DateTime changedAt) => new()
    {
        Id = Guid.NewGuid(),
        Bucket = "verify",
        EmailHash = hash,
        EncryptedEmail = _encryptor.Encrypt(email),
        EncryptedName = _encryptor.Encrypt(name),
        Permission = "newsletter",
        Status = ConsentStatus.OptedIn,
        Source = ConsentSource.Admin,
        ChangedAt = changedAt
    };
}
