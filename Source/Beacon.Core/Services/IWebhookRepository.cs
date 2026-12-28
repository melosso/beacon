using Beacon.Core.Models;

namespace Beacon.Core.Services;

public interface IWebhookRepository
{
    Task<WebhookConfig?> GetByBucketAsync(string bucket);
    Task<List<WebhookConfig>> GetAllAsync();
    Task UpsertAsync(WebhookConfig config);
    Task DeleteByBucketAsync(string bucket);
    Task UpdateTriggerStatsAsync(Guid id, DateTime triggeredAt);
    Task AddErrorAsync(WebhookDeliveryError error);
    Task<List<WebhookDeliveryError>> GetRecentErrorsAsync(string bucket, int count = 5);
    Task<List<WebhookDeliveryError>> GetRecentErrorsAsync(IReadOnlyList<string> buckets, int countPerBucket = 5);
    Task DeleteErrorAsync(Guid id);
    Task ClearErrorsAsync(string bucket);
    Task PruneErrorsAsync(int retentionDays = 14);
    Task AddPendingAsync(PendingWebhook pending);
    Task DeletePendingAsync(Guid id);
    Task<List<PendingWebhook>> GetPendingAsync(DateTime createdBefore);
}
