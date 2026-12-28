using Beacon.Core.Models;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Storage;

public sealed class WebhookRepository : IWebhookRepository
{
    private readonly BeaconDbContext _context;

    public WebhookRepository(BeaconDbContext context)
    {
        _context = context;
    }

    public async Task<WebhookConfig?> GetByBucketAsync(string bucket)
    {
        return await _context.WebhookConfigs
            .FirstOrDefaultAsync(w => w.Bucket == bucket);
    }

    public async Task<List<WebhookConfig>> GetAllAsync()
    {
        return await _context.WebhookConfigs.ToListAsync();
    }

    public async Task UpsertAsync(WebhookConfig config)
    {
        var existing = await GetByBucketAsync(config.Bucket);
        if (existing != null)
        {
            existing.EncryptedUrl = config.EncryptedUrl;
            existing.EncryptedMethod = config.EncryptedMethod;
            existing.EncryptedHeaders = config.EncryptedHeaders;
            existing.BodyTemplate = config.BodyTemplate;
            existing.IsEnabled = config.IsEnabled;
            existing.BucketEvents = config.BucketEvents;
            _context.WebhookConfigs.Update(existing);
        }
        else
        {
            config.CreatedAt = DateTime.UtcNow;
            await _context.WebhookConfigs.AddAsync(config);
        }
        
        await _context.SaveChangesAsync();
    }

    public async Task DeleteByBucketAsync(string bucket)
    {
        var config = await GetByBucketAsync(bucket);
        if (config != null)
        {
            _context.WebhookConfigs.Remove(config);
            await _context.SaveChangesAsync();
        }
    }

    public async Task UpdateTriggerStatsAsync(Guid id, DateTime triggeredAt)
    {
        var config = await _context.WebhookConfigs.FindAsync(id);
        if (config != null)
        {
            config.LastTriggeredAt = triggeredAt;
            config.TriggerCount++;
            await _context.SaveChangesAsync();
        }
    }

    public async Task AddErrorAsync(WebhookDeliveryError error)
    {
        await _context.WebhookDeliveryErrors.AddAsync(error);
        await _context.SaveChangesAsync();
    }

    public async Task<List<WebhookDeliveryError>> GetRecentErrorsAsync(string bucket, int count = 5)
    {
        return await _context.WebhookDeliveryErrors
            .Where(e => e.Bucket == bucket)
            .OrderByDescending(e => e.OccurredAt)
            .Take(count)
            .ToListAsync();
    }

    public Task<List<WebhookDeliveryError>> GetRecentErrorsAsync(IReadOnlyList<string> buckets, int countPerBucket = 5) =>
        _context.WebhookConfigs
            .Where(c => buckets.Contains(c.Bucket))
            .SelectMany(c => _context.WebhookDeliveryErrors
                .Where(e => e.Bucket == c.Bucket)
                .OrderByDescending(e => e.OccurredAt)
                .Take(countPerBucket))
            .ToListAsync();

    public async Task DeleteErrorAsync(Guid id)
    {
        var error = await _context.WebhookDeliveryErrors.FindAsync(id);
        if (error != null)
        {
            _context.WebhookDeliveryErrors.Remove(error);
            await _context.SaveChangesAsync();
        }
    }

    public async Task ClearErrorsAsync(string bucket)
    {
        await _context.WebhookDeliveryErrors
            .Where(e => e.Bucket == bucket)
            .ExecuteDeleteAsync();
    }

    public async Task PruneErrorsAsync(int retentionDays = 14)
    {
        var cutoff = DateTime.UtcNow.AddDays(-retentionDays);
        await _context.WebhookDeliveryErrors
            .Where(e => e.OccurredAt < cutoff)
            .ExecuteDeleteAsync();
    }

    public async Task AddPendingAsync(PendingWebhook pending)
    {
        _context.PendingWebhooks.Add(pending);
        try
        {
            await _context.SaveChangesAsync();
        }
        finally
        {
            _context.Entry(pending).State = EntityState.Detached;
        }
    }

    public Task DeletePendingAsync(Guid id) =>
        _context.PendingWebhooks.Where(p => p.Id == id).ExecuteDeleteAsync();

    public Task<List<PendingWebhook>> GetPendingAsync(DateTime createdBefore) =>
        _context.PendingWebhooks.AsNoTracking().Where(p => p.CreatedAt < createdBefore).OrderBy(p => p.CreatedAt).ToListAsync();
}
