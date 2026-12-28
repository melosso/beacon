namespace Beacon.Core.Models;

public sealed class EmailQueueState
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public int ConsecutiveErrors { get; set; }
    public DateTime? PausedAt { get; set; }
    public string? LastError { get; set; }
}
