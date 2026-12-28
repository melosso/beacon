using Beacon.Core.Models;
using Beacon.Core.Services;

namespace Beacon.Tests.Fakes;

internal sealed class InMemoryConsentRepository : IConsentRepository
{
    private readonly Dictionary<string, ConsentRecord> _records = new();

    public Task<ConsentRecord?> GetAsync(string bucket, string emailHash, string permission)
    {
        var key = $"{bucket}:{emailHash}:{permission}";
        _records.TryGetValue(key, out var record);
        return Task.FromResult(record);
    }

    public Task<IReadOnlyList<(string EmailHash, string Permission, ConsentStatus Status)>> GetStatusesAsync(
        string bucket, IReadOnlyCollection<string> emailHashes, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<(string, string, ConsentStatus)>>(_records.Values
            .Where(r => r.Bucket == bucket && emailHashes.Contains(r.EmailHash))
            .Select(r => (r.EmailHash, r.Permission, r.Status)).ToList());

    public Task<bool> UpsertAsync(ConsentRecord record, string? actorId = null, bool insertOnly = false, string? issuedBy = null)
    {
        var key = $"{record.Bucket}:{record.EmailHash}:{record.Permission}";
        if (_records.TryGetValue(key, out var existing) && (insertOnly || !ConsentTransition.IsAllowed(existing.Status, record.Status)))
            return Task.FromResult(false);
        _records[key] = record;
        return Task.FromResult(true);
    }

    public async Task<ConsentAuditEntry?> UpsertWithAuditAsync(ConsentRecord record, string? actorId = null, string? issuedBy = null)
    {
        var old = (await GetAsync(record.Bucket, record.EmailHash, record.Permission))?.Status;
        if (!await UpsertAsync(record, actorId, issuedBy: issuedBy) || old == record.Status)
            return null;
        return new ConsentAuditEntry
        {
            Id = Guid.NewGuid(), Bucket = record.Bucket, EmailHash = record.EmailHash, Permission = record.Permission,
            OldStatus = old, NewStatus = record.Status, Source = record.Source, ActorId = actorId, IssuedBy = issuedBy,
            ChangedAt = record.ChangedAt
        };
    }

    public Task<PagedResult<ConsentAuditEntry>> GetAuditAsync(
        string? bucket, string? emailHash, int page, int pageSize, CancellationToken ct = default,
        IReadOnlyList<string>? emailHashes = null, string? actorId = null, AuditKind? kind = null, string? actorSearch = null)
        => Task.FromResult(new PagedResult<ConsentAuditEntry>
            { Records = [], Total = 0, Page = page, PageSize = pageSize });

    public Task<Dictionary<string, EncryptedContact>> GetEncryptedEmailsForHashesAsync(
        IReadOnlyList<string> hashes, CancellationToken ct = default)
        => Task.FromResult(new Dictionary<string, EncryptedContact>());

    public Task<IReadOnlyList<BucketInfo>> GetBucketsAsync()
    {
        var buckets = _records.Values
            .GroupBy(r => r.Bucket)
            .Select(g => new BucketInfo
            {
                Name = g.Key,
                TotalRecords = g.Select(r => r.EmailHash).Distinct().Count(),
                TotalConsents = g.Count(),
                OptedInConsents = g.Count(r => r.Status == ConsentStatus.OptedIn),
                Permissions = g.Select(r => r.Permission).Distinct().ToList()
            })
            .ToList();
        return Task.FromResult<IReadOnlyList<BucketInfo>>(buckets);
    }

    public Task<BucketDetails> GetBucketDetailsAsync(string bucket)
    {
        var records = _records.Values.Where(r => r.Bucket == bucket).ToList();
        var permissions = records.Select(r => r.Permission).Distinct().ToList();

        return Task.FromResult(new BucketDetails
        {
            Name = bucket,
            Permissions = permissions,
            Stats = permissions.Select(p => new PermissionStats
            {
                Permission = p,
                OptedIn = records.Count(r => r.Permission == p && r.Status == ConsentStatus.OptedIn),
                OptedOut = records.Count(r => r.Permission == p && r.Status == ConsentStatus.OptedOut)
            }).ToList()
        });
    }

    public Task<PagedResult<EmailPermissions>> GetBucketRecordsAsync(string bucket, int page, int pageSize, string? sortBy = null, string? sortDir = null, string? search = null)
    {
        var bucketRecords = _records.Values.Where(r => r.Bucket == bucket).ToList();

        var emailGroups = bucketRecords
            .GroupBy(r => r.EmailHash)
            .Select(g => new EmailPermissions
            {
                EmailHash = g.Key,
                Permissions = g.ToDictionary(r => r.Permission, r => r.Status == ConsentStatus.OptedIn),
                LastChanged = g.Max(r => r.ChangedAt)
            })
            .OrderByDescending(e => e.LastChanged)
            .ToList();

        var total = emailGroups.Count;
        var pagedRecords = emailGroups
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        return Task.FromResult(new PagedResult<EmailPermissions>
        {
            Records = pagedRecords,
            Total = total,
            Page = page,
            PageSize = pageSize
        });
    }

    public Task<IReadOnlyList<EmailPermissions>> GetAllBucketRecordsAsync(string bucket, CancellationToken ct = default)
    {
        var bucketRecords = _records.Values.Where(r => r.Bucket == bucket).ToList();

        var emailGroups = bucketRecords
            .GroupBy(r => r.EmailHash)
            .Select(g => new EmailPermissions
            {
                EmailHash = g.Key,
                Permissions = g.ToDictionary(r => r.Permission, r => r.Status == ConsentStatus.OptedIn),
                LastChanged = g.Max(r => r.ChangedAt)
            })
            .OrderByDescending(e => e.LastChanged)
            .ToList();

        return Task.FromResult<IReadOnlyList<EmailPermissions>>(emailGroups);
    }

    public async Task<BucketRecordsPage> GetBucketRecordsPageAsync(string bucket, string? after, int limit, CancellationToken ct = default)
    {
        var all = await GetAllBucketRecordsAsync(bucket, ct);
        var rest = all.Where(r => after is null || string.CompareOrdinal(r.EmailHash, after) > 0).OrderBy(r => r.EmailHash, StringComparer.Ordinal).ToList();
        var page = rest.Take(limit).ToList();
        return new BucketRecordsPage(page, rest.Count > limit ? page[^1].EmailHash : null);
    }

    public Task<int> UpdateNameAsync(string emailHash, string? encryptedName) => Task.FromResult(0);

    public Task<int> DeleteRecordAsync(string bucket, string emailHash, string? actorId = null)
    {
        var keysToRemove = _records
            .Where(kv => kv.Value.Bucket == bucket && kv.Value.EmailHash == emailHash)
            .Select(kv => kv.Key)
            .ToList();

        foreach (var key in keysToRemove)
            _records.Remove(key);

        return Task.FromResult(keysToRemove.Count);
    }

    public Task<int> DeleteBucketAsync(string bucket)
    {
        var keysToRemove = _records
            .Where(kv => kv.Value.Bucket == bucket)
            .Select(kv => kv.Key)
            .ToList();

        foreach (var key in keysToRemove)
            _records.Remove(key);

        return Task.FromResult(keysToRemove.Count);
    }

    public List<(string Bucket, string Action, string? Permission, string? ActorId)> ConfigurationAudits { get; } = [];

    public Task AddConfigurationAuditAsync(string bucket, string action, string? permission, string? actorId, CancellationToken ct = default)
    {
        ConfigurationAudits.Add((bucket, action, permission, actorId));
        return Task.CompletedTask;
    }

    public Task<int> DeletePermissionAsync(string bucket, string permission)
    {
        var keysToRemove = _records
            .Where(kv => kv.Value.Bucket == bucket && kv.Value.Permission == permission)
            .Select(kv => kv.Key)
            .ToList();

        foreach (var key in keysToRemove)
            _records.Remove(key);

        return Task.FromResult(keysToRemove.Count);
    }

    public Task<bool> EmailExistsInBucketAsync(string bucket, string emailHash)
    {
        return Task.FromResult(_records.Values.Any(r => r.Bucket == bucket && r.EmailHash == emailHash));
    }

    public Task<IReadOnlyList<ConsentRecord>> GetByEmailAsync(string bucket, string emailHash)
    {
        var records = _records.Values
            .Where(r => r.Bucket == bucket && r.EmailHash == emailHash)
            .ToList();
        return Task.FromResult<IReadOnlyList<ConsentRecord>>(records);
    }

    public Task<PagedResult<IdentityInfo>> GetIdentitiesAsync(int page, int pageSize, string? sortBy = null, string? sortDir = null, string? search = null, CancellationToken ct = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<EmailPermissions>> GetBucketRecordsByHashesAsync(string bucket, IReadOnlyList<string> hashes, CancellationToken ct = default)
        => throw new NotImplementedException();

    public IAsyncEnumerable<IdentityInfo> StreamIdentitiesAsync(string? bucket = null, string? sortBy = null, string? sortDir = null, CancellationToken ct = default)
        => throw new NotImplementedException();

    public Task<PagedResult<IdentityInfo>> GetIdentitiesByHashesAsync(IReadOnlyList<string> hashes, int page, int pageSize, string? sortBy = null, string? sortDir = null, CancellationToken ct = default)
        => throw new NotImplementedException();

    public Task<IReadOnlyList<ConsentRecord>> GetByEmailHashesAsync(IReadOnlyList<string> emailHashes, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<ConsentRecord>>(_records.Values.Where(r => emailHashes.Contains(r.EmailHash)).ToList());

    public Task<IdentityDetails?> GetIdentityDetailsAsync(string emailHash)
    {
        var subs = _records.Values
            .Where(r => r.EmailHash == emailHash)
            .GroupBy(r => r.Bucket)
            .Select(g => new BucketSubscription
            {
                Bucket = g.Key,
                Permissions = g.ToDictionary(r => r.Permission, r => r.Status == ConsentStatus.OptedIn),
                LastChanged = g.Max(r => r.ChangedAt)
            })
            .OrderBy(b => b.Bucket)
            .ToList();

        if (subs.Count == 0) return Task.FromResult<IdentityDetails?>(null);

        var details = new IdentityDetails
        {
            EmailHash = emailHash,
            EncryptedEmail = _records.Values
                .FirstOrDefault(r => r.EmailHash == emailHash && r.EncryptedEmail != null)?.EncryptedEmail,
            Subscriptions = subs
        };

        return Task.FromResult<IdentityDetails?>(details);
    }

    private readonly HashSet<string> _suppressed = new(StringComparer.Ordinal);

    public Task<IReadOnlySet<string>> GetSuppressedAsync(IReadOnlyCollection<string> emailHashes, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlySet<string>>(emailHashes.Where(_suppressed.Contains).ToHashSet(StringComparer.Ordinal));

    public Task<IReadOnlyList<string>> SetSuppressedAsync(IReadOnlyCollection<string> emailHashes, bool suppressed, ConsentSource source, string? actorId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>(emailHashes.Distinct().Where(h => suppressed ? _suppressed.Add(h) : _suppressed.Remove(h)).ToList());

    public Task<IDisposable> BeginTransactionAsync() => Task.FromResult<IDisposable>(new NoOpDisposable());
    public Task CommitTransactionAsync() => Task.CompletedTask;

    public Task DeleteAuditEntriesByEmailHashAsync(string emailHash, string bucket, CancellationToken ct = default) => Task.CompletedTask;
    public Task<int> AnonymiseOptedOutAsync(DateTime cutoff, string actorId, CancellationToken ct = default) => Task.FromResult(0);
    public Task<int> PurgePendingConfirmationAsync(DateTime cutoff, string actorId, CancellationToken ct = default) => Task.FromResult(0);
    public Task<int> CountOptedOutToAnonymiseAsync(DateTime cutoff, CancellationToken ct = default) => Task.FromResult(0);
    public Task<int> CountPendingConfirmationToPurgeAsync(DateTime cutoff, CancellationToken ct = default) => Task.FromResult(0);
    public Task<IReadOnlyList<ConsentRecord>> ListOptedOutToAnonymiseAsync(DateTime cutoff, int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ConsentRecord>>([]);
    public Task<IReadOnlyList<ConsentRecord>> ListPendingConfirmationToPurgeAsync(DateTime cutoff, int limit, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ConsentRecord>>([]);

    private sealed class NoOpDisposable : IDisposable
    {
        public void Dispose() { }
    }
}
