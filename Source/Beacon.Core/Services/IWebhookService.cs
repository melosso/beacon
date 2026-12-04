using Beacon.Core.Models;

namespace Beacon.Core.Services;

public interface IWebhookService
{
    Task<WebhookConfig?> GetWebhookConfigAsync(string bucket);
    Task<string?> SaveWebhookConfigAsync(string bucket, string url, string method, Dictionary<string, string>? headers, string? bodyTemplate, bool bucketEvents = false);
    Task<string?> RotateWebhookSecretAsync(string bucket);
    Task<bool> SetWebhookEnabledAsync(string bucket, bool enabled);
    Task<IReadOnlyList<WebhookConfig>> GetWebhookConfigsAsync();
    Task DeleteWebhookConfigAsync(string bucket);
    Task TriggerWebhookAsync(string bucket, WebhookTriggerData data);
    Task TriggerBucketEventAsync(BucketChangedEvent bucketEvent);
    Task<IReadOnlyList<string>> GetWebhookBucketsAsync();
    /// <summary>Queues pending deliveries created before the cutoff, signed for the current webhook configuration.</summary>
    Task ReplayPendingAsync(DateTime createdBefore);
}
