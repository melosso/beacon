using System.Security.Cryptography;
using System.Text;
using Beacon.Core.Models;
using Beacon.Core.Security;

namespace Beacon.Core.Services;

public sealed class ConsentService {
    private readonly IConsentRepository _repository;
    private readonly IBeaconCacheService _cache;
    private readonly ISystemConfigurationService _config;
    private readonly EmailHasher _emailHasher;
    private readonly Encryptor _encryptor;

    public ConsentService(
        IConsentRepository repository,
        IBeaconCacheService cache,
        ISystemConfigurationService config,
        EmailHasher emailHasher,
        Encryptor encryptor)
    {
        _repository = repository;
        _cache = cache;
        _config = config;
        _emailHasher = emailHasher;
        _encryptor = encryptor;
    }

    public async Task<ConsentStatus> CheckAsync(string bucket, string email, string permission)
    {
        var normalizedBucket = NormalizeBucket(bucket);
        var emailHash = _emailHasher.Hash(email);
        var normalizedPermission = NormalizePermission(permission);

        // ponytail: one uncached key read per check; cache it with prefix eviction if check latency matters.
        if (await IsSuppressedAsync(email))
            return ConsentStatus.OptedOut;

        var cfg = _config.Get();
        if (cfg.EnableCaching && cfg.CacheConsentRecords)
        {
            var key = CacheKeys.Consent(normalizedBucket, emailHash, normalizedPermission);
            var ttl = TimeSpan.FromSeconds(cfg.CacheTtlSeconds);
            var box = await _cache.GetOrCreateAsync(
                key,
                ct => FetchConsentStatusBoxAsync(normalizedBucket, emailHash, normalizedPermission, ct),
                ttl);
            return box.Status;
        }

        return await FetchConsentStatusAsync(normalizedBucket, emailHash, normalizedPermission);
    }

    /// <summary>Status of each bucket, email and permission, in request order. Runs one query per bucket.</summary>
    public async Task<ConsentStatus[]> CheckBatchAsync(IReadOnlyList<(string Bucket, string Email, string Permission)> items, CancellationToken ct = default)
    {
        var keys = items.Select(i => (Bucket: NormalizeBucket(i.Bucket), EmailHash: _emailHasher.Hash(i.Email), Permission: NormalizePermission(i.Permission))).ToArray();
        // Reads the database: writes evict the cache, so the database is the source of truth.
        var stored = new Dictionary<(string, string, string), ConsentStatus>();
        foreach (var bucket in keys.GroupBy(k => k.Bucket))
        {
            foreach (var row in await _repository.GetStatusesAsync(bucket.Key, bucket.Select(k => k.EmailHash).Distinct().ToList(), ct))
                stored[(bucket.Key, row.EmailHash, row.Permission)] = row.Status;
        }
        var suppressed = await _repository.GetSuppressedAsync(keys.Select(k => k.EmailHash).Distinct().ToList(), ct);
        return keys.Select(k => suppressed.Contains(k.EmailHash) ? ConsentStatus.OptedOut : stored.GetValueOrDefault(k, ConsentStatus.OptedIn)).ToArray();
    }

    public async Task<bool> IsSuppressedAsync(string email) =>
        (await _repository.GetSuppressedAsync([_emailHasher.Hash(email)])).Count > 0;

    /// <summary>Sets or lifts the suppression of each email across all buckets. Returns the email hashes whose state changed.</summary>
    public Task<IReadOnlyList<string>> SetSuppressedAsync(IReadOnlyCollection<string> emails, bool suppressed, ConsentSource source, string? actorId, CancellationToken ct = default) =>
        _repository.SetSuppressedAsync(emails.Select(_emailHasher.Hash).ToList(), suppressed, source, actorId, ct);

    private async Task<ConsentStatusBox> FetchConsentStatusBoxAsync(
        string bucket, string emailHash, string permission, CancellationToken ct = default)
    {
        var record = await _repository.GetAsync(bucket, emailHash, permission);
        return new ConsentStatusBox(record?.Status ?? ConsentStatus.OptedIn);
    }

    private async Task<ConsentStatus> FetchConsentStatusAsync(
        string bucket, string emailHash, string permission, CancellationToken ct = default)
    {
        var record = await _repository.GetAsync(bucket, emailHash, permission);
        return record?.Status ?? ConsentStatus.OptedIn;
    }

    private sealed record ConsentStatusBox(ConsentStatus Status);

    /// <summary>Opts out each permission. Returns the audit entries of permissions whose status changed.</summary>
    public async Task<IReadOnlyList<ConsentAuditEntry>> ProcessOptOutAsync(string bucket, string email, string[] permissions, string token, ConsentSource source, string? customFieldsJson = null, string? actorId = null, string? issuedBy = null)
    {
        var normalizedBucket = NormalizeBucket(bucket);
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var emailHash = _emailHasher.Hash(normalizedEmail);
        var encryptedEmail = _encryptor.Encrypt(normalizedEmail);
        var tokenHash = ComputeTokenHash(token);

        var changes = new List<ConsentAuditEntry>();
        foreach (var permission in permissions)
        {
            var normalizedPermission = NormalizePermission(permission);
            var record = new ConsentRecord
            {
                Id = Guid.NewGuid(),
                Bucket = normalizedBucket,
                EmailHash = emailHash,
                EncryptedEmail = encryptedEmail,
                Permission = normalizedPermission,
                Status = ConsentStatus.OptedOut,
                Source = source,
                ChangedAt = DateTime.UtcNow,
                TokenHash = tokenHash,
                CustomFields = customFieldsJson
            };

            if (await _repository.UpsertWithAuditAsync(record, actorId, issuedBy) is { } audit)
                changes.Add(audit);
            await _cache.RemoveAsync(CacheKeys.Consent(normalizedBucket, emailHash, normalizedPermission));
        }

        return changes;
    }

    public async Task OverrideAsync(string bucket, string email, string permission, ConsentStatus status,
        string? customFieldsJson = null, string? actorId = null,
        ConsentSource source = ConsentSource.Admin, string? consentText = null, string? name = null, string? issuedBy = null)
    {
        var normalizedBucket = NormalizeBucket(bucket);
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var emailHash = _emailHasher.Hash(normalizedEmail);
        var encryptedEmail = _encryptor.Encrypt(normalizedEmail);
        var normalizedPermission = NormalizePermission(permission);
        var encryptedName = !string.IsNullOrWhiteSpace(name) ? _encryptor.Encrypt(name.Trim()) : null;

        var record = new ConsentRecord
        {
            Id = Guid.NewGuid(),
            Bucket = normalizedBucket,
            EmailHash = emailHash,
            EncryptedEmail = encryptedEmail,
            EncryptedName = encryptedName,
            Permission = normalizedPermission,
            Status = status,
            Source = source,
            ChangedAt = DateTime.UtcNow,
            CustomFields = customFieldsJson,
            ConsentText = consentText
        };

        await _repository.UpsertAsync(record, actorId, issuedBy: issuedBy);
        await _cache.RemoveAsync(CacheKeys.Consent(normalizedBucket, emailHash, normalizedPermission));
    }

    public async Task<bool> EnsureAsync(string bucket, string email, string permission, ConsentStatus status,
        string? customFieldsJson = null, string? consentText = null,
        ConsentSource source = ConsentSource.Admin, string? actorId = null, string? name = null)
    {
        var normalizedBucket = NormalizeBucket(bucket);
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var emailHash = _emailHasher.Hash(normalizedEmail);
        var normalizedPermission = NormalizePermission(permission);

        var encryptedEmail = _encryptor.Encrypt(normalizedEmail);
        var encryptedName = !string.IsNullOrWhiteSpace(name) ? _encryptor.Encrypt(name.Trim()) : null;
        var record = new ConsentRecord
        {
            Id = Guid.NewGuid(),
            Bucket = normalizedBucket,
            EmailHash = emailHash,
            EncryptedEmail = encryptedEmail,
            EncryptedName = encryptedName,
            Permission = normalizedPermission,
            Status = status,
            Source = source,
            ChangedAt = DateTime.UtcNow,
            CustomFields = customFieldsJson,
            ConsentText = consentText
        };

        if (!await _repository.UpsertAsync(record, actorId, insertOnly: true))
            return false;
        await _cache.RemoveAsync(CacheKeys.Consent(normalizedBucket, emailHash, normalizedPermission));
        return true;
    }

    public Task<IDisposable> BeginTransactionAsync() => _repository.BeginTransactionAsync();
    public Task CommitTransactionAsync() => _repository.CommitTransactionAsync();

    private static string ComputeTokenHash(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string NormalizeBucket(string bucket)
    {
        return bucket.Trim().ToLowerInvariant();
    }

    private static string NormalizePermission(string permission)
    {
        return permission.Trim().ToLowerInvariant().Replace(' ', '_');
    }
}
