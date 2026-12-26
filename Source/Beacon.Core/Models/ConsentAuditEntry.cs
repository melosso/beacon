namespace Beacon.Core.Models;

/// <summary>Audit activity type. New types extend this enum; existing rows default to <see cref="ConsentChange"/>.</summary>
public enum AuditKind
{
    ConsentChange = 0,
    Feedback = 1,
    Configuration = 2
}

public sealed class ConsentAuditEntry
{
    public const int MaxActorLength = 100;

    /// <summary>Actor name cut to <see cref="MaxActorLength"/>, the column limit.</summary>
    public static string TrimActor(string actor) => actor.Length <= MaxActorLength ? actor : actor[..MaxActorLength];

    public AuditKind Kind { get; set; }
    /// <summary>Id of the audit entry this entry refers to, such as the opt-out of a feedback answer.</summary>
    public Guid? ParentId { get; set; }
    public Guid Id { get; set; }
    public required string Bucket { get; set; }
    public required string EmailHash { get; set; }
    public required string Permission { get; set; }
    public ConsentStatus? OldStatus { get; set; }
    public ConsentStatus NewStatus { get; set; }
    public ConsentSource Source { get; set; }
    public string? ActorId { get; set; }
    public string? IssuedBy { get; set; }
    public DateTime ChangedAt { get; set; }
    public string? CustomFields { get; set; }
    /// <summary>Bucket event type (<see cref="BucketEventType"/>) of a <see cref="AuditKind.Configuration"/> entry.</summary>
    public string? Action { get; set; }
}
