using System.Text.Json;

namespace Beacon.Core.Models;

/// <summary>Admin input for one survey reason. A null Id adds a reason.</summary>
public sealed record SurveyReasonInput(Guid? Id, string? Label);

public sealed record SurveyReason(Guid Id, string Label)
{
    public const int MaxReasons = 8;
    public const int MaxLabelLength = 80;

    /// <summary>Time limit for answering, counted from the opt-out.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);

    public static SurveyReason[] Read(string? json) =>
        json is null ? [] : JsonSerializer.Deserialize<SurveyReason[]>(json) ?? [];

    /// <summary>Validates admin input. Known ids retain their id; new labels get a new id. Returns false on invalid input.</summary>
    public static bool TryConfigure(SurveyReasonInput?[] reasons, SurveyReason[] existing, out string? config)
    {
        config = null;
        if (reasons.Length > MaxReasons)
            return false;

        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid>();
        var updated = new List<SurveyReason>(reasons.Length);
        foreach (var reason in reasons)
        {
            if (reason?.Label?.Trim() is not { Length: >= 1 and <= MaxLabelLength } label || !labels.Add(label))
                return false;
            if (reason.Id is { } id && (!ids.Add(id) || !existing.Any(item => item.Id == id)))
                return false;
            updated.Add(new SurveyReason(reason.Id ?? Guid.NewGuid(), label));
        }

        config = updated.Count == 0 ? null : JsonSerializer.Serialize(updated);
        return true;
    }

    /// <summary>Survey state of a bucket: null if active, else the blocking condition.</summary>
    public static string? Blocker(bool moduleEnabled, int reasons, bool archived) => (moduleEnabled, reasons, archived) switch
    {
        (false, _, _) => "module_off",
        (_, _, true) => "archived",
        (_, < 2, _) => "too_few_reasons",
        _ => null
    };
}

/// <summary>Unsubscribe survey offered for one opt-out, keyed by the opt-out's first audit entry. Reason fields are null until answered; Label is the reason text at submit time.</summary>
public sealed class SurveyResponse
{
    public Guid AuditEntryId { get; set; }
    public DateTime OfferedAt { get; set; }
    public Guid? ReasonId { get; set; }
    public string? Label { get; set; }
    public DateTime? SubmittedAt { get; set; }
}
