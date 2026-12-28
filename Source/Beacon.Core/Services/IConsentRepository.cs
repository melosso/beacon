using Beacon.Core.Models;

namespace Beacon.Core.Services;

public interface IConsentRepository
{
    Task<ConsentRecord?> GetAsync(string bucket, string emailHash, string permission);
    /// <summary>Stored consents of <paramref name="emailHashes"/> in one bucket. Contacts without a stored consent return no row.</summary>
    Task<IReadOnlyList<(string EmailHash, string Permission, ConsentStatus Status)>> GetStatusesAsync(string bucket, IReadOnlyCollection<string> emailHashes, CancellationToken ct = default);
    /// <summary>Inserts or updates the record subject to <see cref="ConsentTransition"/>. Returns false if no write occurs.</summary>
    /// <param name="insertOnly">If true: an existing record is never updated.</param>
    Task<bool> UpsertAsync(ConsentRecord record, string? actorId = null, bool insertOnly = false, string? issuedBy = null);
    /// <summary>Same write as <see cref="UpsertAsync"/>. Returns the audit entry if the status changed.</summary>
    Task<ConsentAuditEntry?> UpsertWithAuditAsync(ConsentRecord record, string? actorId = null, string? issuedBy = null);
    Task<PagedResult<ConsentAuditEntry>> GetAuditAsync(string? bucket, string? emailHash, int page, int pageSize, CancellationToken ct = default, IReadOnlyList<string>? emailHashes = null, string? actorId = null, AuditKind? kind = null, string? actorSearch = null);

    // Admin queries
    Task<IReadOnlyList<BucketInfo>> GetBucketsAsync();
    Task<BucketDetails> GetBucketDetailsAsync(string bucket);
    Task<PagedResult<EmailPermissions>> GetBucketRecordsAsync(string bucket, int page, int pageSize, string? sortBy = null, string? sortDir = null, string? search = null);
    Task<IReadOnlyList<EmailPermissions>> GetAllBucketRecordsAsync(string bucket, CancellationToken ct = default);
    /// <summary>One page of bucket records ordered by email hash. <paramref name="after"/> is the <see cref="BucketRecordsPage.Next"/> of the previous page.</summary>
    Task<BucketRecordsPage> GetBucketRecordsPageAsync(string bucket, string? after, int limit, CancellationToken ct = default);
    /// <summary>Deletes the bucket's records and queued emails. Audit entries are kept.</summary>
    Task<int> DeleteBucketAsync(string bucket);
    /// <summary>Writes a <see cref="AuditKind.Configuration"/> entry for a bucket change.</summary>
    Task AddConfigurationAuditAsync(string bucket, string action, string? permission, string? actorId, CancellationToken ct = default);
    Task<int> DeletePermissionAsync(string bucket, string permission);
    Task<int> DeleteRecordAsync(string bucket, string emailHash, string? actorId = null);
    Task<int> UpdateNameAsync(string emailHash, string? encryptedName);
    Task<bool> EmailExistsInBucketAsync(string bucket, string emailHash);
    Task<IReadOnlyList<ConsentRecord>> GetByEmailAsync(string bucket, string emailHash);
    Task<PagedResult<IdentityInfo>> GetIdentitiesAsync(int page, int pageSize, string? sortBy = null, string? sortDir = null, string? search = null, CancellationToken ct = default);
    /// <summary>Every identity with its encrypted contact, in sort order, without loading the list in memory.</summary>
    IAsyncEnumerable<IdentityInfo> StreamIdentitiesAsync(string? bucket = null, string? sortBy = null, string? sortDir = null, CancellationToken ct = default);
    Task<IReadOnlyList<EmailPermissions>> GetBucketRecordsByHashesAsync(string bucket, IReadOnlyList<string> hashes, CancellationToken ct = default);
    Task<PagedResult<IdentityInfo>> GetIdentitiesByHashesAsync(IReadOnlyList<string> hashes, int page, int pageSize, string? sortBy = null, string? sortDir = null, CancellationToken ct = default);
    Task<Dictionary<string, EncryptedContact>> GetEncryptedEmailsForHashesAsync(IReadOnlyList<string> hashes, CancellationToken ct = default);
    Task<IdentityDetails?> GetIdentityDetailsAsync(string emailHash);
    Task<IReadOnlyList<ConsentRecord>> GetByEmailHashesAsync(IReadOnlyList<string> emailHashes, CancellationToken ct = default);
    Task<IDisposable> BeginTransactionAsync();
    Task CommitTransactionAsync();

    // Suppression
    /// <summary>Subset of <paramref name="emailHashes"/> with a suppression row.</summary>
    Task<IReadOnlySet<string>> GetSuppressedAsync(IReadOnlyCollection<string> emailHashes, CancellationToken ct = default);
    /// <summary>Inserts or deletes the suppression row of each hash. Returns the hashes whose state changed.</summary>
    Task<IReadOnlyList<string>> SetSuppressedAsync(IReadOnlyCollection<string> emailHashes, bool suppressed, ConsentSource source, string? actorId, CancellationToken ct = default);

    // Erasure
    Task DeleteAuditEntriesByEmailHashAsync(string emailHash, string bucket, CancellationToken ct = default);

    // Data policy operations
    /// <summary>Removes personal data from opted-out records older than <paramref name="cutoff"/>. Writes one Erasure audit entry per record, attributed to <paramref name="actorId"/>.</summary>
    Task<int> AnonymiseOptedOutAsync(DateTime cutoff, string actorId, CancellationToken ct = default);
    /// <summary>Sets pending confirmation records older than <paramref name="cutoff"/> to OptedOut and removes their personal data.</summary>
    Task<int> PurgePendingConfirmationAsync(DateTime cutoff, string actorId, CancellationToken ct = default);
    Task<int> CountOptedOutToAnonymiseAsync(DateTime cutoff, CancellationToken ct = default);
    Task<int> CountPendingConfirmationToPurgeAsync(DateTime cutoff, CancellationToken ct = default);
    /// <summary>Records the retention policy anonymises at <paramref name="cutoff"/>, oldest first.</summary>
    Task<IReadOnlyList<ConsentRecord>> ListOptedOutToAnonymiseAsync(DateTime cutoff, int limit, CancellationToken ct = default);
    /// <summary>Records the pending confirmation policy purges at <paramref name="cutoff"/>, oldest first.</summary>
    Task<IReadOnlyList<ConsentRecord>> ListPendingConfirmationToPurgeAsync(DateTime cutoff, int limit, CancellationToken ct = default);
}

public sealed class BucketInfo
{
    public required string Name { get; init; }
    public int TotalRecords { get; init; }
    /// <summary>Consents in the bucket: one per record and permission.</summary>
    public int TotalConsents { get; init; }
    public int OptedInConsents { get; init; }
    public IReadOnlyList<string> Permissions { get; init; } = [];
}

public sealed record EncryptedContact(string? EncryptedEmail, string? EncryptedName);

public sealed class IdentityInfo
{
    public required string EmailHash { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? EncryptedEmail { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? EncryptedName { get; init; }
    public string? Email { get; set; }
    public string? Name { get; set; }
    public int BucketCount { get; init; }
    public DateTime FirstSeen { get; init; }
    public DateTime LastChanged { get; init; }
}

public sealed class IdentityDetails
{
    public required string EmailHash { get; init; }
    public string? EncryptedEmail { get; init; }
    public string? EncryptedName { get; init; }
    public required IReadOnlyList<BucketSubscription> Subscriptions { get; init; }
}

public sealed class BucketDetails
{
    public required string Name { get; init; }
    public IReadOnlyList<string> Permissions { get; init; } = [];
    public IReadOnlyList<PermissionStats> Stats { get; init; } = [];
}

public sealed class PermissionStats
{
    public required string Permission { get; init; }
    public int OptedIn { get; init; }
    public int OptedOut { get; init; }
}

public sealed class EmailPermissions
{
    public required string EmailHash { get; init; }
    // Ciphertext is storage detail: responses include the decrypted Email and Name.
    [System.Text.Json.Serialization.JsonIgnore] public string? EncryptedEmail { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? EncryptedName { get; init; }
    public string? Email { get; set; }
    public string? Name { get; set; }
    public required Dictionary<string, bool> Permissions { get; init; }
    /// <summary>Permissions awaiting double opt-in confirmation; <see cref="Permissions"/> reports them as false.</summary>
    public IReadOnlyList<string> PendingPermissions { get; init; } = [];
    public DateTime FirstSeen { get; init; }
    public DateTime LastChanged { get; init; }
    public Dictionary<string, string>? CustomFields { get; init; }
}

public sealed class BucketSubscription
{
    public required string Bucket { get; init; }
    public required Dictionary<string, bool> Permissions { get; init; }
    /// <summary>Permissions awaiting double opt-in confirmation; <see cref="Permissions"/> reports them as false.</summary>
    public IReadOnlyList<string> PendingPermissions { get; init; } = [];
    public DateTime LastChanged { get; init; }
}

public sealed class PagedResult<T>
{
    public required IReadOnlyList<T> Records { get; init; }
    public int Total { get; init; }
    public int Page { get; init; }
    public int PageSize { get; init; }
}

/// <summary>Page of bucket records. <see cref="Next"/> is null on the last page.</summary>
public sealed record BucketRecordsPage(IReadOnlyList<EmailPermissions> Records, string? Next);
