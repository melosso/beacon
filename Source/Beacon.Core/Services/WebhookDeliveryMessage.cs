namespace Beacon.Core.Services;

public sealed class WebhookDeliveryMessage
{
    public required Guid WebhookConfigId { get; init; }
    public required string Url { get; init; }
    public required string Method { get; init; }
    public Dictionary<string, string>? Headers { get; init; }
    public string? Body { get; init; }
    public string? SignatureHeader { get; init; }
    /// <summary>Standard Webhooks <c>webhook-id</c>: identical on every retry of one event.</summary>
    public string WebhookId { get; init; } = $"msg_{Guid.NewGuid():N}";
    /// <summary>Standard Webhooks <c>webhook-timestamp</c> in Unix seconds.</summary>
    public long Timestamp { get; init; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    /// <summary>Standard Webhooks <c>webhook-signature</c>: <c>v1,</c> + base64 HMAC-SHA256 of <c>id.timestamp.body</c>.</summary>
    public string? StandardSignature { get; init; }
    public required string Bucket { get; init; }
    /// <summary>Id of the <see cref="Models.PendingWebhook"/> row deleted after delivery.</summary>
    public Guid? PendingId { get; init; }
}
