using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Beacon.Storage;

public static class StorageConfiguration
{
    public static IServiceCollection AddBeaconStorage(
        this IServiceCollection services,
        string provider,
        string connectionString)
    {
        services.AddDbContextPool<BeaconDbContext>(options =>
        {
            switch (provider.ToLowerInvariant())
            {
                case "sqlite":
                    options.UseSqlite(connectionString, SqliteOptions).AddInterceptors(SqliteTempStoreInterceptor.Instance);
                    break;
                case "sqlserver":
                    options.UseSqlServer(connectionString);
                    break;
                case "postgres":
                case "postgresql":
                    options.UseNpgsql(connectionString);
                    break;
                case "mysql":
                    options.UseMySQL(connectionString);
                    break;
                default:
                    throw new ArgumentException($"Unsupported database provider: {provider}");
            }
        });

        services.AddScoped<ApiKeyRepository>();
        services.AddScoped<EmailQueueRepository>();
        services.AddScoped<BucketOptionsRepository>();
        services.AddScoped<SurveyRepository>();
        services.AddScoped<EmailSenderService>();

        services.AddSingleton<EmailDispatchTrigger>();
        services.AddHostedService<EmailQueueWorker>();

        services.AddSingleton<DataPolicyTrigger>();
        services.AddScoped<WorkflowTaskRepository>();
        services.AddScoped<DataPolicyService>();
        services.AddHostedService<DataPolicyWorker>();
        services.AddSingleton<DatabaseOptimizer>();
        services.AddHostedService<DatabaseOptimizationWorker>();
        
        services.AddHostedService<ConsentAuditBackfillService>();

        return services;
    }

    internal static void SqliteOptions(SqliteDbContextOptionsBuilder options) =>
        options.UseParameterizedCollectionMode(ParameterTranslationMode.Parameter);

    // EF Core creates a savepoint per SaveChanges in a transaction. SQLite writes savepoint journals over 64 KiB to temp files.
    private sealed class SqliteTempStoreInterceptor : DbConnectionInterceptor
    {
        public static readonly SqliteTempStoreInterceptor Instance = new();

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA temp_store=MEMORY;";
            command.ExecuteNonQuery();
        }

        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA temp_store=MEMORY;";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
