namespace Beacon.Core.Models;

/// <summary>Opt-out of every bucket for one email hash. Consent checks return opted out while the row exists.</summary>
public sealed class Suppression
{
    public required string EmailHash { get; set; }
    public ConsentSource Source { get; set; }
    public string? ActorId { get; set; }
    public DateTime CreatedAt { get; set; }
}
