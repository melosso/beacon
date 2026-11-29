using System.Text.Json.Serialization;

namespace Beacon.Core.Models;

public sealed class WebhookTriggerData
{
    public required string Bucket { get; set; }
    public required string Email { get; set; }
    public required string EmailHash { get; set; }
    public required List<PermissionState> Permissions { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string? CustomFields { get; set; }
}

public sealed class PermissionState
{
    public required string Permission { get; set; }
    public required ConsentStatus Status { get; set; }
}

/// <summary>Body of a bucket change webhook: the event type and the bucket state after the change.</summary>
public sealed record BucketChangedEvent(string Type, string Bucket, IReadOnlyList<string> Permissions, bool IsArchived, DateTime Timestamp)
{
    /// <summary>Added or removed permission. Set on permission events.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Permission { get; init; }
}

/// <summary>Values of <see cref="BucketChangedEvent.Type"/>. Extend-only.</summary>
public static class BucketEventType
{
    public const string Archived = "bucket.archived";
    public const string Unarchived = "bucket.unarchived";
    public const string Deleted = "bucket.deleted";
    public const string PermissionAdded = "bucket.permission_added";
    public const string PermissionRemoved = "bucket.permission_removed";
}
