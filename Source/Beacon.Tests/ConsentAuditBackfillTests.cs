using Beacon.Core.Models;
using Beacon.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Beacon.Tests;

public class ConsentAuditBackfillTests
{
    [Fact]
    public async Task BackfillAsync_OnACurrentSchema_AddsOneConsentEntryPerRecord()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync(ct);
        await using var services = new ServiceCollection().AddDbContext<BeaconDbContext>(o => o.UseSqlite(connection, Beacon.Storage.StorageConfiguration.SqliteOptions)).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
        DatabaseMigrator.Initialize(db);
        db.ConsentRecords.Add(new ConsentRecord { Id = Guid.NewGuid(), Bucket = "b", EmailHash = "h", Permission = "news", Status = ConsentStatus.OptedIn, Source = ConsentSource.Api, ChangedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(ct);

        await new ConsentAuditBackfillService(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ConsentAuditBackfillService>.Instance).BackfillAsync(ct);

        var entry = Assert.Single(await db.ConsentAuditEntries.AsNoTracking().ToListAsync(ct));
        Assert.Equal((AuditKind.ConsentChange, "b", ConsentStatus.OptedIn), (entry.Kind, entry.Bucket, entry.NewStatus));
    }
}
