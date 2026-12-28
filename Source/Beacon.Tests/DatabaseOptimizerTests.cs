using Beacon.Core.Models;
using Beacon.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Beacon.Tests;

public sealed class DatabaseOptimizerTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("beacon-optimize-").FullName;
    private readonly ServiceProvider _services;

    public DatabaseOptimizerTests()
    {
        _services = new ServiceCollection()
            .AddDbContext<BeaconDbContext>(o => o.UseSqlite($"Data Source={Path.Combine(_directory, "beacon.db")};Pooling=False", Beacon.Storage.StorageConfiguration.SqliteOptions))
            .BuildServiceProvider();
        using var scope = _services.CreateScope();
        DatabaseMigrator.Initialize(scope.ServiceProvider.GetRequiredService<BeaconDbContext>());
    }

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Run_FreesDeletedPagesAndWritesIndexStatistics()
    {
        var ct = TestContext.Current.CancellationToken;
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
            db.ConsentRecords.AddRange(Enumerable.Range(0, 5000).Select(i => new ConsentRecord
            {
                Id = Guid.NewGuid(), Bucket = "b", EmailHash = $"{i:x64}", Permission = "newsletter",
                EncryptedEmail = new string('x', 200), ChangedAt = DateTime.UtcNow
            }));
            await db.SaveChangesAsync(ct);
            await db.ConsentRecords.Where(r => r.EmailHash.CompareTo($"{4000:x64}") < 0).ExecuteDeleteAsync(ct);
        }

        var optimizer = new DatabaseOptimizer(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<DatabaseOptimizer>.Instance);
        var run = await optimizer.RunAsync(vacuum: true, ct);

        Assert.NotNull(run);
        Assert.True(run.SizeAfter < run.SizeBefore, $"{run.SizeBefore} -> {run.SizeAfter}");
        using var check = _services.CreateScope();
        var stats = await check.ServiceProvider.GetRequiredService<BeaconDbContext>().Database
            .SqlQuery<long>($"SELECT COUNT(*) AS Value FROM sqlite_stat1 WHERE tbl = 'ConsentRecords'").SingleAsync(ct);
        Assert.True(stats > 0);
        Assert.Same(run, optimizer.LastRun);
    }
}
