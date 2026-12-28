using System.Security.Cryptography;
using System.Text;
using Beacon.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Storage;

public sealed class EmailQueueRepository {
    private const string ServerErrorPrefix = "Server error: ";

    private readonly BeaconDbContext _db;

    public EmailQueueRepository(BeaconDbContext db) => _db = db;

    public async Task EnqueueAsync(EmailQueueEntry entry)
    {
        _db.EmailQueueEntries.Add(entry);
        await _db.SaveChangesAsync();
    }

    public async Task<List<EmailQueueEntry>> GetPendingBatchAsync(int batchSize = 50)
    {
        var now = DateTime.UtcNow;
        return await _db.EmailQueueEntries
            .Where(e => e.Status == EmailQueueStatus.Pending
                     && (e.NextAttemptAt == null || e.NextAttemptAt <= now)
                     && e.ExpiresAt > now)
            .OrderBy(e => e.CreatedAt)
            .Take(batchSize)
            .ToListAsync();
    }

    public async Task MarkSentAsync(Guid id, DateTime sentAt)
    {
        var expiresAt = sentAt + EmailQueueEntry.LinkLifetime;
        await _db.EmailQueueEntries
            .Where(e => e.Id == id && e.Status == EmailQueueStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, EmailQueueStatus.Sent)
                .SetProperty(e => e.SentAt, sentAt)
                .SetProperty(e => e.ExpiresAt, expiresAt)
                .SetProperty(e => e.AttemptCount, e => e.AttemptCount + 1));
    }

    public async Task MarkFailedAsync(Guid id, string error, DateTime? nextAttemptAt)
    {
        await _db.EmailQueueEntries
            .Where(e => e.Id == id && e.Status == EmailQueueStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, nextAttemptAt.HasValue ? EmailQueueStatus.Pending : EmailQueueStatus.Failed)
                .SetProperty(e => e.LastError, error)
                .SetProperty(e => e.NextAttemptAt, nextAttemptAt)
                .SetProperty(e => e.AttemptCount, e => e.AttemptCount + 1));
    }

    public async Task<EmailQueueEntry?> GetByConfirmationTokenAsync(string token)
    {
        var tokenHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
        return await _db.EmailQueueEntries.FirstOrDefaultAsync(e => e.ConfirmationToken == tokenHash);
    }

    /// <summary>Sets an open, unexpired entry to Confirmed. Returns false for Confirmed, Cancelled, Expired or expired entries.</summary>
    public async Task<bool> MarkConfirmedAsync(Guid id, DateTime confirmedAt)
    {
        return await _db.EmailQueueEntries
            .Where(e => e.Id == id
                     && e.ExpiresAt > confirmedAt
                     && (e.Status == EmailQueueStatus.Pending || e.Status == EmailQueueStatus.Sent || e.Status == EmailQueueStatus.Failed))
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, EmailQueueStatus.Confirmed)
                .SetProperty(e => e.ConfirmedAt, confirmedAt)) == 1;
    }

    /// <summary>Cancels every entry for the key that MarkConfirmedAsync accepts: a newer email supersedes their links.</summary>
    public async Task CancelPendingAsync(string bucket, string emailHash, string permission)
    {
        await _db.EmailQueueEntries
            .Where(e => e.Bucket == bucket &&
                        e.EmailHash == emailHash &&
                        e.Permission == permission &&
                        (e.Status == EmailQueueStatus.Pending || e.Status == EmailQueueStatus.Sent || e.Status == EmailQueueStatus.Failed))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, EmailQueueStatus.Cancelled));
    }

    /// <summary>Sets expired entries to Expired. During a pause, unsent entries are kept until <paramref name="retentionDays"/> after creation.</summary>
    public async Task PruneExpiredAsync(int retentionDays = 90)
    {
        var now = DateTime.UtcNow;
        var createdBefore = (await GetStateAsync()).PausedAt is null ? now : now.AddDays(-retentionDays);
        await _db.EmailQueueEntries
            .Where(e => e.ExpiresAt <= now
                     && (e.Status == EmailQueueStatus.Sent || (e.Status == EmailQueueStatus.Pending && e.CreatedAt <= createdBefore)))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, EmailQueueStatus.Expired));
    }

    public async Task<int> DeleteOldAsync(DateTime olderThan)
    {
        return await _db.EmailQueueEntries
            .Where(e => e.CreatedAt < olderThan
                     && (e.Status == EmailQueueStatus.Confirmed
                      || e.Status == EmailQueueStatus.Failed
                      || e.Status == EmailQueueStatus.Expired
                      || e.Status == EmailQueueStatus.Cancelled))
            .ExecuteDeleteAsync();
    }

    public async Task<EmailQueueState> GetStateAsync(CancellationToken ct = default) =>
        await _db.EmailQueueStates.AsNoTracking().SingleOrDefaultAsync(ct) ?? new EmailQueueState();

    public Task<int> CountPendingAsync(CancellationToken ct = default) =>
        _db.EmailQueueEntries.CountAsync(e => e.Status == EmailQueueStatus.Pending, ct);

    /// <summary>Counts a server error, once per email until a reset or resume. Returns true if this error pauses the queue.</summary>
    public async Task<bool> RecordServerErrorAsync(Guid entryId, string code, int limit)
    {
        // One undeliverable email cannot reach the limit alone.
        var marked = await _db.EmailQueueEntries
            .Where(e => e.Id == entryId && (e.LastError == null || !e.LastError.StartsWith(ServerErrorPrefix)))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.LastError, ServerErrorPrefix + code));
        if (marked == 0) return false;

        if (await IncrementErrorsAsync(code) == 0)
        {
            var state = new EmailQueueState { ConsecutiveErrors = 1, LastError = code };
            _db.EmailQueueStates.Add(state);
            try
            {
                await _db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // Another instance created the row.
                if (await IncrementErrorsAsync(code) == 0) throw;
            }
            finally
            {
                _db.Entry(state).State = EntityState.Detached;
            }
        }

        var now = DateTime.UtcNow;
        return await _db.EmailQueueStates
            .Where(s => s.PausedAt == null && s.ConsecutiveErrors >= limit)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.PausedAt, now)) == 1;
    }

    private Task<int> IncrementErrorsAsync(string code) =>
        _db.EmailQueueStates.ExecuteUpdateAsync(s => s
            .SetProperty(e => e.ConsecutiveErrors, e => e.ConsecutiveErrors + 1)
            .SetProperty(e => e.LastError, code));

    /// <summary>Clears the error count after a successful send. A pause stays until <see cref="ResumeAsync"/>.</summary>
    public async Task ResetServerErrorsAsync()
    {
        var reset = await _db.EmailQueueStates
            .Where(s => s.PausedAt == null && s.ConsecutiveErrors > 0)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.ConsecutiveErrors, 0)
                .SetProperty(e => e.LastError, (string?)null));
        if (reset == 0) return;

        await _db.EmailQueueEntries
            .Where(e => e.Status == EmailQueueStatus.Pending && e.LastError != null && e.LastError.StartsWith(ServerErrorPrefix))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.LastError, (string?)null));
    }

    /// <summary>Ends a pause, clears the error count and restarts the link lifetime of waiting emails. Returns false if the queue is not paused.</summary>
    public async Task<bool> ResumeAsync(CancellationToken ct = default)
    {
        if ((await GetStateAsync(ct)).PausedAt is null) return false;

        // Runs before the pause ends: cleanup expires overdue entries of an active queue.
        var expiresAt = DateTime.UtcNow + EmailQueueEntry.LinkLifetime;
        await _db.EmailQueueEntries
            .Where(e => e.Status == EmailQueueStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.ExpiresAt, expiresAt)
                .SetProperty(e => e.LastError, (string?)null), ct);

        return await _db.EmailQueueStates
            .Where(s => s.PausedAt != null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.PausedAt, (DateTime?)null)
                .SetProperty(e => e.ConsecutiveErrors, 0)
                .SetProperty(e => e.LastError, (string?)null), ct) == 1;
    }
}
