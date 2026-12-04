using Beacon.Core.Models;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Storage;

/// <summary>Unsubscribe survey reads and the single answer write.</summary>
public sealed class SurveyRepository(BeaconDbContext db, ISystemConfigurationService config)
{
    /// <summary>Reasons offered for the bucket. Empty if the module is off, the bucket is archived or fewer than two reasons exist.</summary>
    public async Task<SurveyReason[]> GetActiveReasonsAsync(string bucket, CancellationToken ct)
    {
        if (!config.Get().EnableUnsubscribeSurveys)
            return [];
        var reasons = SurveyReason.Read(await db.BucketOptions.AsNoTracking().Where(option => option.Bucket == bucket)
            .Select(option => option.SurveyConfig).SingleOrDefaultAsync(ct));
        var archived = reasons.Length >= 2 && await db.ArchivedBuckets.AnyAsync(b => b.Bucket == bucket, ct);
        return SurveyReason.Blocker(true, reasons.Length, archived) is null ? reasons : [];
    }

    /// <summary>Records the survey offer for an opt-out audit entry.</summary>
    public async Task OfferAsync(Guid auditEntryId, CancellationToken ct)
    {
        var offer = new SurveyResponse { AuditEntryId = auditEntryId, OfferedAt = DateTime.UtcNow };
        db.SurveyResponses.Add(offer);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            db.Entry(offer).State = EntityState.Detached;
        }
    }

    /// <summary>Records the answer and its <see cref="AuditKind.Feedback"/> audit entry for a recipient's own offered opt-out within <see cref="SurveyReason.Window"/>. Returns false if the survey is closed. Returns true for a repeat answer and retains the first answer.</summary>
    public async Task<bool> TryRecordAsync(Guid auditEntryId, string bucket, string emailHash, SurveyReason reason, CancellationToken ct)
    {
        var optOut = await db.ConsentAuditEntries.AsNoTracking()
            .Where(entry => entry.Id == auditEntryId && entry.Bucket == bucket && entry.EmailHash == emailHash
                && entry.Kind == AuditKind.ConsentChange && entry.Source == ConsentSource.Url && entry.NewStatus == ConsentStatus.OptedOut)
            .Select(entry => new { entry.Permission, entry.ChangedAt })
            .SingleOrDefaultAsync(ct);
        if (optOut is null || DateTime.UtcNow - DateTime.SpecifyKind(optOut.ChangedAt, DateTimeKind.Utc) > SurveyReason.Window)
            return false;

        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // First answer wins: concurrent answers match zero rows.
        var answered = await db.SurveyResponses
            .Where(row => row.AuditEntryId == auditEntryId && row.ReasonId == null)
            .ExecuteUpdateAsync(update => update
                .SetProperty(row => row.ReasonId, reason.Id)
                .SetProperty(row => row.Label, reason.Label)
                .SetProperty(row => row.SubmittedAt, now), ct);
        if (answered == 0)
            return await db.SurveyResponses.AnyAsync(row => row.AuditEntryId == auditEntryId && row.ReasonId != null, ct);

        var feedback = new ConsentAuditEntry
        {
            Id = Guid.NewGuid(), Kind = AuditKind.Feedback, ParentId = auditEntryId, Bucket = bucket, EmailHash = emailHash,
            Permission = optOut.Permission, OldStatus = ConsentStatus.OptedOut, NewStatus = ConsentStatus.OptedOut,
            Source = ConsentSource.Url, ChangedAt = now
        };
        db.ConsentAuditEntries.Add(feedback);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            db.Entry(feedback).State = EntityState.Detached;
        }
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>Number of surveys offered for the bucket.</summary>
    public Task<int> CountOfferedAsync(string bucket, CancellationToken ct) => ForBucket(bucket).CountAsync(ct);

    /// <summary>Answer count per reason id for the bucket.</summary>
    public Task<Dictionary<Guid, int>> CountByReasonAsync(string bucket, CancellationToken ct) =>
        ForBucket(bucket).Where(response => response.ReasonId != null)
            .GroupBy(response => response.ReasonId!.Value)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(group => group.Key, group => group.Count, ct);

    private IQueryable<SurveyResponse> ForBucket(string bucket) =>
        db.SurveyResponses.AsNoTracking()
            .Join(db.ConsentAuditEntries.Where(entry => entry.Bucket == bucket),
                response => response.AuditEntryId, entry => entry.Id, (response, _) => response);

    /// <summary>Survey rows keyed by opt-out audit entry id.</summary>
    public Task<Dictionary<Guid, SurveyResponse>> GetForAuditAsync(IReadOnlyCollection<Guid> auditEntryIds, CancellationToken ct) =>
        db.SurveyResponses.AsNoTracking().Where(response => auditEntryIds.Contains(response.AuditEntryId))
            .ToDictionaryAsync(response => response.AuditEntryId, ct);
}
