using System.Diagnostics;
using Beacon.Core.Services;
using Cronos;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Beacon.Storage;

/// <summary>Result of one optimization run. Sizes are the database file in bytes.</summary>
public sealed record DatabaseOptimizationRun(DateTime FinishedAt, double DurationMs, long SizeBefore, long SizeAfter, bool Vacuumed);

/// <summary>Runs SQLite maintenance: <c>VACUUM</c> reclaims free pages, <c>ANALYZE</c> refreshes index statistics. One run at a time.</summary>
public sealed class DatabaseOptimizer(IServiceScopeFactory scopeFactory, ILogger<DatabaseOptimizer> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Last completed run since process start.</summary>
    public DatabaseOptimizationRun? LastRun { get; private set; }

    public bool IsRunning => _gate.CurrentCount == 0;

    /// <summary>Whether the configured provider supports optimization.</summary>
    public bool IsSupported()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<BeaconDbContext>().Database.IsSqlite();
    }

    /// <summary>Runs the optimization. Returns null if a run is in progress or the provider is not SQLite.</summary>
    public async Task<DatabaseOptimizationRun?> RunAsync(bool vacuum, CancellationToken ct)
    {
        if (!await _gate.WaitAsync(0, ct))
            return null;
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<BeaconDbContext>();
            if (!db.Database.IsSqlite())
                return null;

            // VACUUM rewrites the whole file: the default 30 s timeout is too short for large databases.
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(30));
            var before = await SizeAsync(db, ct);
            var sw = Stopwatch.StartNew();
            if (vacuum)
            {
                // VACUUM writes a full database copy to temp storage. temp_store=MEMORY stores that copy in RAM.
                await db.Database.ExecuteSqlRawAsync("PRAGMA temp_store=FILE; VACUUM;", ct);
                // VACUUM in WAL mode copies every page to the WAL file: truncate it.
                await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", ct);
            }
            // analysis_limit samples each index: ANALYZE stays fast on large tables.
            await db.Database.ExecuteSqlRawAsync("PRAGMA analysis_limit=1000; ANALYZE;", ct);
            sw.Stop();

            LastRun = new DatabaseOptimizationRun(DateTime.UtcNow, sw.Elapsed.TotalMilliseconds, before, await SizeAsync(db, ct), vacuum);
            logger.LogInformation("Database optimized in {DurationMs:F0} ms: {Before} to {After} bytes (vacuum={Vacuum})",
                LastRun.DurationMs, before, LastRun.SizeAfter, vacuum);
            return LastRun;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static Task<long> SizeAsync(BeaconDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<long>($"SELECT page_count * page_size AS Value FROM pragma_page_count(), pragma_page_size()").SingleAsync(ct);
}

/// <summary>Runs <see cref="DatabaseOptimizer"/> on <c>optimizationCron</c> while <c>enableOptimization</c> is on.</summary>
public sealed class DatabaseOptimizationWorker(IServiceScopeFactory scopeFactory, DatabaseOptimizer optimizer, ILogger<DatabaseOptimizationWorker> logger) : BackgroundService
{
    private const string DefaultCron = "0 3 * * 0";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Minute ticks: schedule changes apply within a minute; a restart never triggers a run.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        var last = DateTimeOffset.UtcNow;
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var now = DateTimeOffset.UtcNow;
                var config = ReadConfig();
                var due = Cron(config.OptimizationCron).GetNextOccurrence(last, TimeZoneInfo.Utc) <= now;
                last = now;
                if (!due || !config.EnableOptimization)
                    continue;
                try { await optimizer.RunAsync(config.OptimizationVacuum, stoppingToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogError(ex, "Scheduled database optimization failed"); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogDebug("Database optimization worker stopped");
        }
    }

    private SystemConfig ReadConfig()
    {
        using var scope = scopeFactory.CreateScope();
        return scope.ServiceProvider.GetRequiredService<ISystemConfigurationService>().Get();
    }

    private CronExpression Cron(string expression)
    {
        if (CronExpression.TryParse(expression, out var cron))
            return cron;
        logger.LogWarning("Invalid optimization cron {Cron}: using {Default}", expression, DefaultCron);
        return CronExpression.Parse(DefaultCron);
    }
}
