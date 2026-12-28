using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Beacon.Storage;

public sealed class ConsentAuditBackfillService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ConsentAuditBackfillService> _logger;

    public ConsentAuditBackfillService(
        IServiceScopeFactory scopeFactory,
        ILogger<ConsentAuditBackfillService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await BackfillAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best-effort one-time data migration; never let it take the host down at boot.
            _logger.LogError(ex, "Audit backfill failed; continuing startup");
        }
    }

    internal async Task BackfillAsync(CancellationToken stoppingToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();

        // The INSERT below uses SQLite-only functions (randomblob, hex, random) and unquoted
        // identifiers, which fold to lowercase on PostgreSQL. Same guard as DatabaseMigrator.
        if (!db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) ?? true)
            return;

        using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, stoppingToken);

        var auditCount = await db.Database
            .SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM ConsentAuditEntries")
            .SingleAsync(stoppingToken);

        if (auditCount > 0)
        {
            await tx.RollbackAsync(stoppingToken);
            return;
        }

        var consentCount = await db.ConsentRecords.CountAsync(stoppingToken);
        if (consentCount == 0)
        {
            await tx.RollbackAsync(stoppingToken);
            return;
        }

        _logger.LogInformation(
            "Audit backfill: populating {Count} consent records into ConsentAuditEntries",
            consentCount);

        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO ConsentAuditEntries
                (Id, Bucket, EmailHash, Permission, OldStatus, NewStatus, Source, ActorId, ChangedAt, Kind)
            SELECT
                lower(
                    hex(randomblob(4)) || '-' ||
                    hex(randomblob(2)) || '-4' ||
                    substr(hex(randomblob(2)), 2) || '-' ||
                    substr('89ab', (abs(random()) % 4) + 1, 1) ||
                    substr(hex(randomblob(2)), 2) || '-' ||
                    hex(randomblob(6))
                ),
                Bucket, EmailHash, Permission,
                NULL, Status, Source, NULL, ChangedAt, 0
            FROM ConsentRecords
            """, stoppingToken);

        await tx.CommitAsync(stoppingToken);
        _logger.LogInformation("Audit backfill: complete");
    }
}
