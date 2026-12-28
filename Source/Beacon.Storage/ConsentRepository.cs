using System.Linq.Expressions;
using System.Text.Json;
using Beacon.Core.Models;
using Beacon.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace Beacon.Storage;

public sealed class ConsentRepository : IConsentRepository
{
    private readonly BeaconDbContext _context;

    public ConsentRepository(BeaconDbContext context)
    {
        _context = context;
    }

    public async Task<ConsentRecord?> GetAsync(string bucket, string emailHash, string permission)
    {
        return await _context.ConsentRecords
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Bucket == bucket && r.EmailHash == emailHash && r.Permission == permission);
    }

    public async Task<IReadOnlyList<(string EmailHash, string Permission, ConsentStatus Status)>> GetStatusesAsync(
        string bucket, IReadOnlyCollection<string> emailHashes, CancellationToken ct = default)
    {
        var rows = await _context.ConsentRecords
            .AsNoTracking()
            .Where(r => r.Bucket == bucket && emailHashes.Contains(r.EmailHash))
            .Select(r => new { r.EmailHash, r.Permission, r.Status })
            .ToListAsync(ct);
        return rows.Select(r => (r.EmailHash, r.Permission, r.Status)).ToList();
    }

    public async Task<bool> UpsertAsync(ConsentRecord record, string? actorId = null, bool insertOnly = false, string? issuedBy = null) =>
        (await WriteAsync(record, actorId, insertOnly, issuedBy)).Written;

    public async Task<ConsentAuditEntry?> UpsertWithAuditAsync(ConsentRecord record, string? actorId = null, string? issuedBy = null) =>
        (await WriteAsync(record, actorId, insertOnly: false, issuedBy)).Audit;

    private async Task<(bool Written, ConsentAuditEntry? Audit)> WriteAsync(
        ConsentRecord record, string? actorId, bool insertOnly, string? issuedBy)
    {
        for (var attempt = 0; ; attempt++)
        {
            var existing = await FindAsync(record);
            if (existing is not null && !Accepts(existing, record, insertOnly))
                return (false, null);

            ConsentStatus? oldStatus = existing?.Status;

            if (existing is null)
                _context.ConsentRecords.Add(record);
            else
            {
                ApplyUpdate(existing, record);
                if (_context.Entry(existing).State == EntityState.Unchanged)
                {
                    _context.Entry(existing).State = EntityState.Detached;
                    return (false, null);
                }
            }

            var audit = oldStatus != record.Status ? BuildAuditEntry(record, oldStatus, actorId, issuedBy) : null;
            if (audit is not null)
                _context.ConsentAuditEntries.Add(audit);

            try
            {
                await _context.SaveChangesAsync();
                // Batches write up to 1000 records in one scope: each tracked record slows the next save.
                _context.Entry(existing ?? record).State = EntityState.Detached;
                if (audit is not null)
                    _context.Entry(audit).State = EntityState.Detached;
                return (true, audit);
            }
            catch (DbUpdateException ex) when (attempt < MaxWriteRetries && (ex is DbUpdateConcurrencyException || IsUniqueConstraintViolation(ex)))
            {
                // Lost a concurrent insert or status change: reload and re-check the transition.
                _context.ChangeTracker.Clear();
            }
        }
    }

    private const int MaxWriteRetries = 3;

    private Task<ConsentRecord?> FindAsync(ConsentRecord record) =>
        _context.ConsentRecords.FirstOrDefaultAsync(r
            => r.Bucket == record.Bucket
            && r.EmailHash == record.EmailHash
            && r.Permission == record.Permission);

    private static bool Accepts(ConsentRecord existing, ConsentRecord incoming, bool insertOnly) =>
        !insertOnly && ConsentTransition.IsAllowed(existing.Status, incoming.Status);

    private static void ApplyUpdate(ConsentRecord target, ConsentRecord src)
    {
        // ChangedAt is the time of the last status change; a pending renewal restarts the confirmation window.
        if (target.Status != src.Status || src.Status == ConsentStatus.PendingConfirmation)
        {
            target.Status = src.Status;
            target.Source = src.Source;
            target.ChangedAt = src.ChangedAt;
            target.TokenHash = src.TokenHash;
            target.ExpiresAt = src.ExpiresAt;
        }
        target.EncryptedEmail ??= src.EncryptedEmail;
        target.EncryptedName ??= src.EncryptedName;
        if (src.CustomFields is not null)
            target.CustomFields = src.CustomFields;
    }

    private static ConsentAuditEntry BuildAuditEntry(ConsentRecord record, ConsentStatus? oldStatus, string? actorId, string? issuedBy) =>
        new()
        {
            Id = Guid.NewGuid(),
            Bucket = record.Bucket,
            EmailHash = record.EmailHash,
            Permission = record.Permission,
            OldStatus = oldStatus,
            NewStatus = record.Status,
            Source = record.Source,
            ActorId = actorId,
            IssuedBy = issuedBy,
            ChangedAt = record.ChangedAt,
            CustomFields = record.CustomFields
        };

    /// <summary>Whether <paramref name="ex"/> is a unique index violation on any supported provider.</summary>
    public static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        var msg = ex.InnerException?.Message;
        if (msg is null) return false;
        return msg.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase)  // SQLite
            || msg.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)              // SQL Server
            || msg.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)            // MySQL
            || msg.Contains("unique constraint", StringComparison.OrdinalIgnoreCase);         // PostgreSQL
    }

    public async Task<PagedResult<ConsentAuditEntry>> GetAuditAsync(
        string? bucket, string? emailHash, int page, int pageSize, CancellationToken ct = default,
        IReadOnlyList<string>? emailHashes = null, string? actorId = null, AuditKind? kind = null, string? actorSearch = null)
    {
        var query = _context.ConsentAuditEntries.AsNoTracking();
        if (kind is { } type)
            query = query.Where(e => e.Kind == type);
        if (!string.IsNullOrWhiteSpace(bucket))
            query = query.Where(e => e.Bucket == bucket);
        if (!string.IsNullOrWhiteSpace(actorId))
            query = query.Where(e => e.ActorId == actorId || e.IssuedBy == actorId);
        if (emailHashes is { Count: > MaxHashesPerQuery })
            return await ScanAuditAsync(query, emailHashes.ToHashSet(), actorSearch, page, pageSize, ct);
        if (!string.IsNullOrWhiteSpace(actorSearch))
        {
            var likePat = ContainsPattern(actorSearch);
            var byActor = query.Where(e => EF.Functions.Like(e.ActorId!.ToLower(), likePat) || EF.Functions.Like(e.IssuedBy!.ToLower(), likePat));
            if (emailHashes is { Count: > 0 })
            {
                var matches = query.Where(e => emailHashes.Contains(e.EmailHash)).Select(e => new { e.Id, e.ChangedAt })
                    .Union(byActor.Select(e => new { e.Id, e.ChangedAt }));
                var count = await matches.CountAsync(ct);
                var ids = await matches.OrderByDescending(e => e.ChangedAt).Skip((page - 1) * pageSize).Take(pageSize).Select(e => e.Id).ToListAsync(ct);
                var entries = await _context.ConsentAuditEntries.AsNoTracking().Where(e => ids.Contains(e.Id)).OrderByDescending(e => e.ChangedAt).ToListAsync(ct);
                return new PagedResult<ConsentAuditEntry> { Records = entries, Total = count, Page = page, PageSize = pageSize };
            }

            query = byActor;
        }
        else if (emailHashes is { Count: > 0 })
        {
            query = query.Where(e => emailHashes.Contains(e.EmailHash));
        }
        else if (!string.IsNullOrWhiteSpace(emailHash))
        {
            var hashLower = emailHash.ToLowerInvariant();
            var likePat = hashLower.Contains('*') ? hashLower.Replace('*', '%') : hashLower + '%';
            // Configuration entries have an empty hash: a lone wildcard would match them.
            query = query.Where(e => e.Kind != AuditKind.Configuration && EF.Functions.Like(e.EmailHash, likePat));
        }

        var total = await query.CountAsync(ct);
        var records = await query
            .OrderByDescending(e => e.ChangedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<ConsentAuditEntry>
        {
            Records = records,
            Total = total,
            Page = page,
            PageSize = pageSize
        };
    }

    internal const int MaxHashesPerQuery = 50_000;

    private static string ContainsPattern(string search)
    {
        var text = search.Trim().ToLowerInvariant();
        return text.Contains('*') ? text.Replace('*', '%') : $"%{text}%";
    }

    private async Task<PagedResult<ConsentAuditEntry>> ScanAuditAsync(
        IQueryable<ConsentAuditEntry> query, HashSet<string> emailHashes, string? actorSearch, int page, int pageSize, CancellationToken ct)
    {
        var likePat = string.IsNullOrWhiteSpace(actorSearch) ? "" : ContainsPattern(actorSearch);
        var rows = query.OrderByDescending(e => e.ChangedAt).Select(e => new
        {
            e.Id,
            e.EmailHash,
            ByActor = EF.Functions.Like(e.ActorId!.ToLower(), likePat) || EF.Functions.Like(e.IssuedBy!.ToLower(), likePat)
        }).AsAsyncEnumerable();

        var skip = (page - 1L) * pageSize;
        var total = 0;
        var ids = new List<Guid>(pageSize);
        await foreach (var row in rows.WithCancellation(ct))
        {
            if (!emailHashes.Contains(row.EmailHash) && !(likePat.Length > 0 && row.ByActor)) continue;
            if (++total > skip && ids.Count < pageSize) ids.Add(row.Id);
        }

        var entries = await _context.ConsentAuditEntries.AsNoTracking().Where(e => ids.Contains(e.Id)).OrderByDescending(e => e.ChangedAt).ToListAsync(ct);
        return new PagedResult<ConsentAuditEntry> { Records = entries, Total = total, Page = page, PageSize = pageSize };
    }

    public async Task<IReadOnlyList<BucketInfo>> GetBucketsAsync()
    {
        var summaries = await _context.ConsentRecords
            .AsNoTracking()
            .GroupBy(r => r.Bucket)
            .Select(g => new
            {
                Name = g.Key,
                TotalRecords = g.Select(r => r.EmailHash).Distinct().Count(),
                TotalConsents = g.Count(),
                OptedInConsents = g.Count(r => r.Status == ConsentStatus.OptedIn)
            })
            .ToListAsync();

        var permRows = await _context.ConsentRecords
            .AsNoTracking()
            .Select(r => new { r.Bucket, r.Permission })
            .Distinct()
            .ToListAsync();

        var permsByBucket = permRows
            .GroupBy(x => x.Bucket)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Permission).OrderBy(p => p).ToList());

        return summaries
            .Select(s => new BucketInfo
            {
                Name = s.Name,
                TotalRecords = s.TotalRecords,
                TotalConsents = s.TotalConsents,
                OptedInConsents = s.OptedInConsents,
                Permissions = permsByBucket.TryGetValue(s.Name, out var perms) ? perms : []
            })
            .OrderBy(b => b.Name)
            .ToList();
    }

    public async Task<BucketDetails> GetBucketDetailsAsync(string bucket)
    {
        var rows = await _context.ConsentRecords
            .AsNoTracking()
            .Where(r => r.Bucket == bucket)
            .GroupBy(r => new { r.Permission, r.Status })
            .Select(g => new { g.Key.Permission, g.Key.Status, Count = g.Count() })
            .ToListAsync();

        var permissions = rows.Select(r => r.Permission).Distinct().OrderBy(p => p).ToList();
        var stats = permissions.Select(p => new PermissionStats
        {
            Permission = p,
            OptedIn = rows.Where(r => r.Permission == p && r.Status == ConsentStatus.OptedIn).Sum(r => r.Count),
            OptedOut = rows.Where(r => r.Permission == p && r.Status == ConsentStatus.OptedOut).Sum(r => r.Count)
        }).ToList();

        return new BucketDetails
        {
            Name = bucket,
            Permissions = permissions,
            Stats = stats
        };
    }

    public async Task<PagedResult<EmailPermissions>> GetBucketRecordsAsync(string bucket, int page, int pageSize, string? sortBy = null, string? sortDir = null, string? search = null)
    {
        var baseQuery = _context.ConsentRecords.AsNoTracking().Where(r => r.Bucket == bucket);

        if (!string.IsNullOrWhiteSpace(search))
        {
            baseQuery = WhereHash(baseQuery, search);
        }

        // Group at DB level to get one row per identity with a sort key.
        var grouped = baseQuery
            .GroupBy(r => r.EmailHash)
            .Select(g => new { EmailHash = g.Key, LastChanged = g.Max(r => r.ChangedAt) });

        var total = await grouped.CountAsync();

        var ordered = sortBy?.ToLowerInvariant() switch
        {
            "email" => sortDir == "asc"
                ? grouped.OrderBy(g => g.EmailHash)
                : grouped.OrderByDescending(g => g.EmailHash),
            "lastchanged" => sortDir == "asc"
                ? grouped.OrderBy(g => g.LastChanged)
                : grouped.OrderByDescending(g => g.LastChanged),
            _ => grouped.OrderByDescending(g => g.LastChanged)
        };

        var hashPage = await ordered
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        if (hashPage.Count == 0)
            return new PagedResult<EmailPermissions> { Records = [], Total = total, Page = page, PageSize = pageSize };

        var pagedRecords = await GetBucketRecordsByHashesAsync(bucket, hashPage.Select(h => h.EmailHash).ToList());

        return new PagedResult<EmailPermissions>
        {
            Records = pagedRecords,
            Total = total,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<IReadOnlyList<EmailPermissions>> GetBucketRecordsByHashesAsync(string bucket, IReadOnlyList<string> hashes, CancellationToken ct = default)
    {
        var rows = await _context.ConsentRecords.AsNoTracking().Where(r => r.Bucket == bucket && hashes.Contains(r.EmailHash)).ToListAsync(ct);
        var byHash = GroupByEmail(rows).ToDictionary(e => e.EmailHash);
        return hashes.Where(byHash.ContainsKey).Select(h => byHash[h]).ToList();
    }

    private static IQueryable<ConsentRecord> WhereHash(IQueryable<ConsentRecord> records, string search)
    {
        var hash = search.Trim().ToLowerInvariant();
        if (hash.Length == 64 && !hash.Contains('*')) return records.Where(r => r.EmailHash == hash);
        var likePat = hash.Contains('*') ? hash.Replace('*', '%') : hash + '%';
        return records.Where(r => EF.Functions.Like(r.EmailHash, likePat));
    }

    public async Task<IReadOnlyList<EmailPermissions>> GetAllBucketRecordsAsync(string bucket, CancellationToken ct = default)
    {
        var bucketRecords = await _context.ConsentRecords
            .AsNoTracking()
            .Where(r => r.Bucket == bucket)
            .ToListAsync(ct);

        return GroupByEmail(bucketRecords)
            .OrderByDescending(e => e.LastChanged)
            .ToList();
    }

    public async Task<BucketRecordsPage> GetBucketRecordsPageAsync(string bucket, string? after, int limit, CancellationToken ct = default)
    {
        var inBucket = _context.ConsentRecords.AsNoTracking().Where(r => r.Bucket == bucket);
        var hashes = await inBucket
            .Where(r => after == null || string.Compare(r.EmailHash, after) > 0)
            .Select(r => r.EmailHash)
            .Distinct()
            .OrderBy(h => h)
            .Take(limit + 1)
            .ToListAsync(ct);

        var next = hashes.Count > limit ? hashes[limit - 1] : null;
        if (next is not null)
            hashes.RemoveAt(limit);

        var rows = await inBucket.Where(r => hashes.Contains(r.EmailHash)).ToListAsync(ct);
        return new BucketRecordsPage(GroupByEmail(rows).OrderBy(e => e.EmailHash, StringComparer.Ordinal).ToList(), next);
    }

    private static IEnumerable<EmailPermissions> GroupByEmail(IEnumerable<ConsentRecord> records) =>
        records
            .GroupBy(r => r.EmailHash)
            .Select(g => new EmailPermissions
            {
                EmailHash = g.Key,
                EncryptedEmail = g.FirstOrDefault(r => r.EncryptedEmail != null)?.EncryptedEmail,
                EncryptedName = g.FirstOrDefault(r => r.EncryptedName != null)?.EncryptedName,
                Permissions = g.ToDictionary(r => r.Permission, r => r.Status == ConsentStatus.OptedIn),
                PendingPermissions = g.Where(r => r.Status == ConsentStatus.PendingConfirmation).Select(r => r.Permission).ToList(),
                FirstSeen = g.Min(r => r.ChangedAt),
                LastChanged = g.Max(r => r.ChangedAt),
                CustomFields = DeserializeCustomFields(g.FirstOrDefault(r => r.CustomFields != null)?.CustomFields)
            });

    public async Task DeleteAuditEntriesByEmailHashAsync(string emailHash, string bucket, CancellationToken ct = default)
    {
        await _context.ConsentAuditEntries
            .Where(e => e.EmailHash == emailHash && e.Bucket == bucket)
            .ExecuteDeleteAsync(ct);
    }

    public async Task<int> DeleteBucketAsync(string bucket)
    {
        await _context.EmailQueueEntries
            .Where(e => e.Bucket == bucket)
            .ExecuteDeleteAsync();

        return await _context.ConsentRecords
            .Where(r => r.Bucket == bucket)
            .ExecuteDeleteAsync();
    }

    public async Task AddConfigurationAuditAsync(string bucket, string action, string? permission, string? actorId, CancellationToken ct = default)
    {
        _context.ConsentAuditEntries.Add(new ConsentAuditEntry
        {
            Id = Guid.NewGuid(),
            Kind = AuditKind.Configuration,
            Bucket = bucket,
            EmailHash = "",
            Permission = permission ?? "",
            NewStatus = ConsentStatus.OptedIn,
            Source = ConsentSource.Admin,
            ActorId = actorId,
            Action = action,
            ChangedAt = DateTime.UtcNow
        });
        await _context.SaveChangesAsync(ct);
    }

    public async Task<int> DeletePermissionAsync(string bucket, string permission)
    {
        return await _context.ConsentRecords
            .Where(r => r.Bucket == bucket && r.Permission == permission)
            .ExecuteDeleteAsync();
    }

    public async Task<int> DeleteRecordAsync(string bucket, string emailHash, string? actorId = null)
    {
        await using var tx = _context.Database.CurrentTransaction is null ? await _context.Database.BeginTransactionAsync() : null;
        var erased = await _context.ConsentRecords.AsNoTracking()
            .Where(r => r.Bucket == bucket && r.EmailHash == emailHash)
            .Select(r => new { r.Permission, r.Status })
            .ToListAsync();

        await _context.EmailQueueEntries
            .Where(e => e.Bucket == bucket && e.EmailHash == emailHash)
            .ExecuteDeleteAsync();

        await _context.ConsentAuditEntries
            .Where(e => e.EmailHash == emailHash && e.Bucket == bucket)
            .ExecuteDeleteAsync();

        var deleted = await _context.ConsentRecords
            .Where(r => r.Bucket == bucket && r.EmailHash == emailHash)
            .ExecuteDeleteAsync();

        var now = DateTime.UtcNow;
        _context.ConsentAuditEntries.AddRange(erased.Select(r => new ConsentAuditEntry
        {
            Id = Guid.NewGuid(),
            Bucket = bucket,
            EmailHash = emailHash,
            Permission = r.Permission,
            OldStatus = r.Status,
            NewStatus = ConsentStatus.OptedOut,
            Source = ConsentSource.Erasure,
            ActorId = actorId,
            ChangedAt = now
        }));
        await _context.SaveChangesAsync();
        if (tx is not null) await tx.CommitAsync();

        return deleted;
    }

    public Task<int> UpdateNameAsync(string emailHash, string? encryptedName) =>
        _context.ConsentRecords
            .Where(r => r.EmailHash == emailHash)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.EncryptedName, encryptedName));

    public async Task<bool> EmailExistsInBucketAsync(string bucket, string emailHash)
    {
        return await _context.ConsentRecords
            .AnyAsync(r => r.Bucket == bucket && r.EmailHash == emailHash);
    }

    public async Task<IReadOnlyList<ConsentRecord>> GetByEmailAsync(string bucket, string emailHash)
    {
        return await _context.ConsentRecords
            .Where(r => r.Bucket == bucket && r.EmailHash == emailHash)
            .ToListAsync();
    }

    public async Task<PagedResult<IdentityInfo>> GetIdentitiesAsync(int page, int pageSize, string? sortBy = null, string? sortDir = null, string? search = null, CancellationToken ct = default)
    {
        var baseQuery = _context.ConsentRecords.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            baseQuery = WhereHash(baseQuery, search);
        }

        // Count distinct identities for pagination total, separate query so EF
        // doesn't need to wrap the grouped projection in a subquery count.
        var total = await baseQuery
            .Select(r => r.EmailHash)
            .Distinct()
            .CountAsync(ct);

        var grouped = baseQuery
            .GroupBy(r => r.EmailHash)
            .Select(g => new IdentityInfo
            {
                EmailHash = g.Key,
                BucketCount = g.Select(r => r.Bucket).Distinct().Count(),
                FirstSeen = g.Min(r => r.ChangedAt),
                LastChanged = g.Max(r => r.ChangedAt)
            });

        var paged = await SortIdentities(grouped, sortBy, sortDir)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<IdentityInfo>
        {
            Records = paged,
            Total = total,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<Dictionary<string, EncryptedContact>> GetEncryptedEmailsForHashesAsync(
        IReadOnlyList<string> hashes, CancellationToken ct = default)
    {
        var rows = await _context.ConsentRecords
            .AsNoTracking()
            .Where(r => hashes.Contains(r.EmailHash))
            .GroupBy(r => r.EmailHash)
            .Select(g => new
            {
                EmailHash = g.Key,
                EncryptedEmail = g.Where(r => r.EncryptedEmail != null).Select(r => r.EncryptedEmail).FirstOrDefault(),
                EncryptedName = g.Where(r => r.EncryptedName != null).Select(r => r.EncryptedName).FirstOrDefault()
            })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.EmailHash, r => new EncryptedContact(r.EncryptedEmail, r.EncryptedName));
    }

    public IAsyncEnumerable<IdentityInfo> StreamIdentitiesAsync(string? bucket = null, string? sortBy = null, string? sortDir = null, CancellationToken ct = default)
    {
        _context.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
        var grouped = _context.ConsentRecords.AsNoTracking()
            .Where(r => bucket == null || r.Bucket == bucket)
            .GroupBy(r => r.EmailHash)
            .Select(g => new IdentityInfo
            {
                EmailHash = g.Key,
                EncryptedEmail = g.Max(r => r.EncryptedEmail),
                EncryptedName = g.Max(r => r.EncryptedName),
                BucketCount = g.Select(r => r.Bucket).Distinct().Count(),
                FirstSeen = g.Min(r => r.ChangedAt),
                LastChanged = g.Max(r => r.ChangedAt)
            });
        return SortIdentities(grouped, sortBy, sortDir).AsAsyncEnumerable();
    }

    private static IQueryable<IdentityInfo> SortIdentities(IQueryable<IdentityInfo> grouped, string? sortBy, string? sortDir) =>
        sortBy?.ToLowerInvariant() switch
    {
        "id" => sortDir == "asc"
            ? grouped.OrderBy(i => i.EmailHash)
            : grouped.OrderByDescending(i => i.EmailHash),
        "buckets" => sortDir == "asc"
            ? grouped.OrderBy(i => i.BucketCount)
            : grouped.OrderByDescending(i => i.BucketCount),
        "firstseen" => sortDir == "asc"
            ? grouped.OrderBy(i => i.FirstSeen)
            : grouped.OrderByDescending(i => i.FirstSeen),
        _ => sortDir == "asc"
            ? grouped.OrderBy(i => i.LastChanged)
            : grouped.OrderByDescending(i => i.LastChanged)
    };

    public async Task<PagedResult<IdentityInfo>> GetIdentitiesByHashesAsync(
        IReadOnlyList<string> hashes, int page, int pageSize,
        string? sortBy = null, string? sortDir = null, CancellationToken ct = default)
    {
        if (hashes.Count == 0)
            return new PagedResult<IdentityInfo> { Records = [], Total = 0, Page = page, PageSize = pageSize };

        var baseQuery = _context.ConsentRecords
            .AsNoTracking()
            .Where(r => hashes.Contains(r.EmailHash));

        var total = await baseQuery
            .Select(r => r.EmailHash)
            .Distinct()
            .CountAsync(ct);

        var grouped = baseQuery
            .GroupBy(r => r.EmailHash)
            .Select(g => new IdentityInfo
            {
                EmailHash = g.Key,
                BucketCount = g.Select(r => r.Bucket).Distinct().Count(),
                FirstSeen = g.Min(r => r.ChangedAt),
                LastChanged = g.Max(r => r.ChangedAt)
            });

        var paged = await SortIdentities(grouped, sortBy, sortDir)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<IdentityInfo>
        {
            Records = paged,
            Total = total,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<IdentityDetails?> GetIdentityDetailsAsync(string emailHash)
    {
        var records = await _context.ConsentRecords
            .AsNoTracking()
            .Where(r => r.EmailHash == emailHash)
            .ToListAsync();

        if (records.Count == 0) return null;

        var subscriptions = records
            .GroupBy(r => r.Bucket)
            .Select(g => new BucketSubscription
            {
                Bucket = g.Key,
                Permissions = g.ToDictionary(r => r.Permission, r => r.Status == ConsentStatus.OptedIn),
                PendingPermissions = g.Where(r => r.Status == ConsentStatus.PendingConfirmation).Select(r => r.Permission).ToList(),
                LastChanged = g.Max(r => r.ChangedAt)
            })
            .OrderBy(b => b.Bucket)
            .ToList();

        return new IdentityDetails
        {
            EmailHash = emailHash,
            EncryptedEmail = records.FirstOrDefault(r => r.EncryptedEmail != null)?.EncryptedEmail,
            EncryptedName = records.FirstOrDefault(r => r.EncryptedName != null)?.EncryptedName,
            Subscriptions = subscriptions
        };
    }

    public async Task<IReadOnlyList<ConsentRecord>> GetByEmailHashesAsync(IReadOnlyList<string> emailHashes, CancellationToken ct = default)
    {
        return await _context.ConsentRecords
            .AsNoTracking()
            .Where(r => emailHashes.Contains(r.EmailHash))
            .OrderBy(r => r.EmailHash).ThenBy(r => r.Bucket).ThenBy(r => r.Permission)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlySet<string>> GetSuppressedAsync(IReadOnlyCollection<string> emailHashes, CancellationToken ct = default) =>
        emailHashes.Count == 0
            ? new HashSet<string>()
            : (await _context.Suppressions.AsNoTracking()
                .Where(s => emailHashes.Contains(s.EmailHash))
                .Select(s => s.EmailHash)
                .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

    public async Task<IReadOnlyList<string>> SetSuppressedAsync(IReadOnlyCollection<string> emailHashes, bool suppressed, ConsentSource source, string? actorId, CancellationToken ct = default)
    {
        var existing = await GetSuppressedAsync(emailHashes, ct);
        var changed = emailHashes.Distinct(StringComparer.Ordinal).Where(h => existing.Contains(h) != suppressed).ToList();
        if (changed.Count == 0)
            return changed;

        if (suppressed)
        {
            var now = DateTime.UtcNow;
            _context.Suppressions.AddRange(changed.Select(h => new Suppression { EmailHash = h, Source = source, ActorId = actorId, CreatedAt = now }));
            await _context.SaveChangesAsync(ct);
        }
        else
        {
            await _context.Suppressions.Where(s => changed.Contains(s.EmailHash)).ExecuteDeleteAsync(ct);
        }
        return changed;
    }

    public async Task<IDisposable> BeginTransactionAsync()
    {
        return await _context.Database.BeginTransactionAsync();
    }

    public async Task CommitTransactionAsync()
    {
        if (_context.Database.CurrentTransaction != null)
        {
            await _context.Database.CurrentTransaction.CommitAsync();
        }
    }

    public async Task<int> AnonymiseOptedOutAsync(DateTime cutoff, string actorId, CancellationToken ct = default)
    {
        await using var tx = _context.Database.CurrentTransaction is null ? await _context.Database.BeginTransactionAsync(ct) : null;
        var affected = await OptedOutWithPersonalData(cutoff).AsNoTracking()
            .Concat(OptedOutWithAuditLeft(cutoff).AsNoTracking())
            .Select(r => new { r.Bucket, r.EmailHash, r.Permission })
            .ToListAsync(ct);
        await OptedOutWithPersonalData(cutoff).ExecuteUpdateAsync(ScrubPersonalData, ct);
        await ScrubAuditAsync(cutoff, ct);
        var now = DateTime.UtcNow;
        _context.ConsentAuditEntries.AddRange(affected.Select(r => new ConsentAuditEntry
        {
            Id = Guid.NewGuid(),
            Bucket = r.Bucket,
            EmailHash = r.EmailHash,
            Permission = r.Permission,
            OldStatus = ConsentStatus.OptedOut,
            NewStatus = ConsentStatus.OptedOut,
            Source = ConsentSource.Erasure,
            ActorId = actorId,
            ChangedAt = now
        }));
        await _context.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return affected.Count;
    }

    public async Task<int> PurgePendingConfirmationAsync(DateTime cutoff, string actorId, CancellationToken ct = default)
    {
        // A deleted row reads as OptedIn: the record stays as an OptedOut suppression entry.
        var candidates = await PendingConfirmationToPurge(cutoff).AsNoTracking().ToListAsync(ct);

        await using var tx = _context.Database.CurrentTransaction is null ? await _context.Database.BeginTransactionAsync(ct) : null;
        var now = DateTime.UtcNow;
        var purged = 0;
        foreach (var r in candidates)
        {
            // Per-row guard: a confirmation or renewal committed after the read keeps its record.
            var rows = await _context.ConsentRecords
                .Where(x => x.Id == r.Id && x.Status == ConsentStatus.PendingConfirmation && x.ChangedAt < cutoff)
                .ExecuteUpdateAsync(s =>
                {
                    ScrubPersonalData(s);
                    s.SetProperty(x => x.Status, ConsentStatus.OptedOut).SetProperty(x => x.ChangedAt, now);
                }, ct);
            if (rows == 0) continue;

            purged++;
            _context.ConsentAuditEntries.Add(new ConsentAuditEntry
            {
                Id = Guid.NewGuid(),
                Bucket = r.Bucket,
                EmailHash = r.EmailHash,
                Permission = r.Permission,
                OldStatus = ConsentStatus.PendingConfirmation,
                NewStatus = ConsentStatus.OptedOut,
                Source = r.Source,
                ActorId = actorId,
                ChangedAt = now
            });
        }

        await _context.SaveChangesAsync(ct);
        await ScrubAuditAsync(cutoff, ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return purged;
    }

    // Count and list share these queries: the preview and the policy run select the same rows.
    private IQueryable<ConsentRecord> OptedOutWithPersonalData(DateTime cutoff) =>
        _context.ConsentRecords.Where(r => r.Status == ConsentStatus.OptedOut && r.ChangedAt < cutoff).Where(HasPersonalData);

    private IQueryable<ConsentRecord> OptedOutWithAuditLeft(DateTime cutoff)
    {
        var auditLeft = _context.ConsentAuditEntries.Where(e => e.CustomFields != null && e.ChangedAt < cutoff);
        return _context.ConsentRecords.Where(r => r.Status == ConsentStatus.OptedOut && r.ChangedAt < cutoff).Where(NoPersonalData)
            .Where(r => auditLeft.Any(e => e.Bucket == r.Bucket && e.EmailHash == r.EmailHash && e.Permission == r.Permission));
    }

    private IQueryable<ConsentRecord> PendingConfirmationToPurge(DateTime cutoff) =>
        _context.ConsentRecords.Where(r => r.Status == ConsentStatus.PendingConfirmation && r.ChangedAt < cutoff);

    public async Task<int> CountOptedOutToAnonymiseAsync(DateTime cutoff, CancellationToken ct = default) =>
        await OptedOutWithPersonalData(cutoff).CountAsync(ct) + await OptedOutWithAuditLeft(cutoff).CountAsync(ct);

    public async Task<IReadOnlyList<ConsentRecord>> ListOptedOutToAnonymiseAsync(DateTime cutoff, int limit, CancellationToken ct = default)
    {
        var withData = await OptedOutWithPersonalData(cutoff).AsNoTracking().OrderBy(r => r.ChangedAt).Take(limit).ToListAsync(ct);
        if (withData.Count >= limit) return withData;
        var auditOnly = await OptedOutWithAuditLeft(cutoff).AsNoTracking().OrderBy(r => r.ChangedAt).Take(limit - withData.Count).ToListAsync(ct);
        return [.. withData.Concat(auditOnly).OrderBy(r => r.ChangedAt)];
    }

    public async Task<IReadOnlyList<ConsentRecord>> ListPendingConfirmationToPurgeAsync(DateTime cutoff, int limit, CancellationToken ct = default) =>
        await PendingConfirmationToPurge(cutoff).AsNoTracking().OrderBy(r => r.ChangedAt).Take(limit).ToListAsync(ct);

    private static readonly Expression<Func<ConsentRecord, bool>> HasPersonalData = r =>
        r.EncryptedEmail != null || r.EncryptedName != null || r.CustomFields != null || r.ConsentText != null;

    private static readonly Expression<Func<ConsentRecord, bool>> NoPersonalData =
        Expression.Lambda<Func<ConsentRecord, bool>>(Expression.Not(HasPersonalData.Body), HasPersonalData.Parameters);

    private static void ScrubPersonalData(UpdateSettersBuilder<ConsentRecord> s) => s
        .SetProperty(r => r.EncryptedEmail, (string?)null)
        .SetProperty(r => r.EncryptedName, (string?)null)
        .SetProperty(r => r.CustomFields, (string?)null)
        .SetProperty(r => r.ConsentText, (string?)null);

    private Task<int> ScrubAuditAsync(DateTime cutoff, CancellationToken ct)
    {
        var scrubbed = _context.ConsentRecords.Where(r => r.Status == ConsentStatus.OptedOut).Where(NoPersonalData);
        return _context.ConsentAuditEntries
            .Where(e => e.CustomFields != null && e.ChangedAt < cutoff
                     && scrubbed.Any(r => r.Bucket == e.Bucket && r.EmailHash == e.EmailHash && r.Permission == e.Permission))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CustomFields, (string?)null), ct);
    }

    public Task<int> CountPendingConfirmationToPurgeAsync(DateTime cutoff, CancellationToken ct = default) =>
        PendingConfirmationToPurge(cutoff).CountAsync(ct);

    private static Dictionary<string, string>? DeserializeCustomFields(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        }
        catch
        {
            return null;
        }
    }
}
