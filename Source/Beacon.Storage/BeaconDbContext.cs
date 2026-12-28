using Beacon.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Storage;

public class BeaconDbContext : DbContext
{
    public BeaconDbContext(DbContextOptions<BeaconDbContext> options) : base(options)
    {
    }

    public DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();
    public DbSet<UsedToken> UsedTokens => Set<UsedToken>();
    public DbSet<WebhookConfig> WebhookConfigs => Set<WebhookConfig>();
    public DbSet<WebhookDeliveryError> WebhookDeliveryErrors => Set<WebhookDeliveryError>();
    public DbSet<PendingWebhook> PendingWebhooks => Set<PendingWebhook>();
    public DbSet<SurveyResponse> SurveyResponses => Set<SurveyResponse>();
    public DbSet<SubmissionForm> SubmissionForms => Set<SubmissionForm>();
    public DbSet<ArchivedBucket> ArchivedBuckets => Set<ArchivedBucket>();
    public DbSet<BucketPermission> BucketPermissions => Set<BucketPermission>();
    public DbSet<SystemConfiguration> SystemConfigurations => Set<SystemConfiguration>();
    public DbSet<EmailQueueEntry> EmailQueueEntries => Set<EmailQueueEntry>();
    public DbSet<EmailQueueState> EmailQueueStates => Set<EmailQueueState>();
    public DbSet<BucketOptions> BucketOptions => Set<BucketOptions>();
    public DbSet<User> Users => Set<User>();
    public DbSet<OidcProvider> OidcProviders => Set<OidcProvider>();
    public DbSet<OidcPendingFlow> OidcPendingFlows => Set<OidcPendingFlow>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<WorkflowTask> WorkflowTasks => Set<WorkflowTask>();
    public DbSet<ConsentAuditEntry> ConsentAuditEntries => Set<ConsentAuditEntry>();
    public DbSet<BrandIdentity> BrandIdentities => Set<BrandIdentity>();
    public DbSet<BucketIdentity> BucketIdentities => Set<BucketIdentity>();
    public DbSet<Suppression> Suppressions => Set<Suppression>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ConsentRecord>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.Property(e => e.EmailHash)
                .HasMaxLength(64)
                .IsRequired();

            entity.Property(e => e.Permission)
                .HasMaxLength(100)
                .IsRequired();

            // Tracked updates fail on a status changed after the read: the transition check stays valid.
            entity.Property(e => e.Status)
                .IsConcurrencyToken();

            entity.Property(e => e.TokenHash)
                .HasMaxLength(64);

            entity.Property(e => e.ConsentText);

            entity.HasIndex(e => new { e.Bucket, e.EmailHash, e.Permission })
                .IsUnique();

            entity.HasIndex(e => e.EmailHash);
        });

        modelBuilder.Entity<UsedToken>(entity =>
        {
            entity.HasKey(e => e.TokenHash);

            entity.Property(e => e.TokenHash)
                .HasMaxLength(64);

            entity.HasIndex(e => e.ExpiresAt);
        });

        modelBuilder.Entity<WebhookConfig>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Bucket)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(e => e.EncryptedUrl)
                .IsRequired();

            entity.Property(e => e.EncryptedMethod)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(e => e.EncryptedSecret);

            entity.HasIndex(e => e.Bucket)
                .IsUnique();
        });

        modelBuilder.Entity<WebhookDeliveryError>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Bucket)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(e => e.ErrorMessage)
                .IsRequired();

            entity.Property(e => e.RequestUrl);
            entity.Property(e => e.RequestMethod).HasMaxLength(10);
            entity.Property(e => e.AttemptCount);
            entity.Property(e => e.StackTrace);

            entity.HasIndex(e => e.Bucket);
        });

        modelBuilder.Entity<PendingWebhook>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Bucket).HasMaxLength(100).IsRequired();
            entity.Property(e => e.WebhookId).HasMaxLength(64).IsRequired();
            entity.HasIndex(e => e.CreatedAt);
        });

        modelBuilder.Entity<Suppression>(entity =>
        {
            entity.HasKey(e => e.EmailHash);
            entity.Property(e => e.EmailHash).HasMaxLength(64);
            entity.Property(e => e.ActorId).HasMaxLength(100);
        });

        modelBuilder.Entity<ArchivedBucket>(entity =>
        {
            entity.HasKey(e => e.Bucket);

            entity.Property(e => e.Bucket)
                .HasMaxLength(100)
                .IsRequired();
        });

        modelBuilder.Entity<BucketPermission>(entity =>
        {
            entity.HasKey(e => new { e.Bucket, e.Permission });

            entity.Property(e => e.Bucket)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(e => e.Permission)
                .HasMaxLength(100)
                .IsRequired();
        });

        modelBuilder.Entity<SystemConfiguration>(entity =>
        {
            entity.ToTable("SystemConfiguration");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Configuration).IsRequired();
        });

        modelBuilder.Entity<EmailQueueState>(entity =>
        {
            entity.ToTable("EmailQueueState");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.Property(e => e.LastError).HasMaxLength(100);
        });

        modelBuilder.Entity<EmailQueueEntry>(entity =>
        {
            entity.ToTable("EmailQueue"); // Match the table name created by DatabaseMigrator
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Bucket).HasMaxLength(100).IsRequired();
            entity.Property(e => e.EmailHash).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Permission).HasMaxLength(100).IsRequired();
            entity.Property(e => e.ConfirmationToken).HasMaxLength(64).IsRequired();
            entity.Property(e => e.ConfirmationUrl).IsRequired();
            entity.HasIndex(e => e.ConfirmationToken).IsUnique();
            entity.HasIndex(e => new { e.Bucket, e.EmailHash, e.Permission, e.Status });
            entity.HasIndex(e => e.Status);
        });

        modelBuilder.Entity<BucketOptions>(entity =>
        {
            entity.HasKey(e => e.Bucket);
            entity.Property(e => e.Bucket).HasMaxLength(100).IsRequired();
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Username)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(e => e.PasswordHash)
                .IsRequired();

            entity.Property(e => e.Salt)
                .IsRequired();

            entity.Property(e => e.Role)
                .HasMaxLength(20)
                .IsRequired();

            entity.Property(e => e.ApiKeyHash)
                .HasMaxLength(64)
                .IsRequired();

            entity.HasIndex(e => e.Username)
                .IsUnique();

            entity.HasIndex(e => e.ApiKeyHash)
                .IsUnique();

            entity.Property(e => e.Provider).HasMaxLength(32);
            entity.Property(e => e.ExternalId).HasMaxLength(255);
            entity.Property(e => e.Email).HasMaxLength(320);
            entity.HasIndex(e => new { e.Provider, e.ExternalId });
            entity.HasIndex(e => e.Email).IsUnique();
        });

        modelBuilder.Entity<OidcProvider>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Slug).HasMaxLength(32).IsRequired();
            entity.Property(e => e.Name).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Authority).HasMaxLength(500).IsRequired();
            entity.Property(e => e.ClientId).HasMaxLength(255).IsRequired();
            entity.Property(e => e.Scopes).HasMaxLength(255).IsRequired();
            entity.Property(e => e.UsernameClaim).HasMaxLength(100).IsRequired();
            entity.Property(e => e.EmailClaim).HasMaxLength(100).IsRequired();
            entity.Property(e => e.CreatedRole).HasMaxLength(20).IsRequired();
            entity.HasIndex(e => e.Slug).IsUnique();
        });

        modelBuilder.Entity<OidcPendingFlow>(entity =>
        {
            entity.HasKey(e => e.State);
            entity.Property(e => e.State).HasMaxLength(64);
            entity.Property(e => e.Verifier).HasMaxLength(128).IsRequired();
            entity.Property(e => e.Nonce).HasMaxLength(64).IsRequired();
            entity.Property(e => e.RedirectUri).HasMaxLength(500).IsRequired();
            entity.HasIndex(e => e.ExpiresAt);
        });

        modelBuilder.Entity<ApiKey>(entity =>
        {
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Name)
                .HasMaxLength(200)
                .IsRequired();

            entity.Property(e => e.KeyHash)
                .HasMaxLength(64)
                .IsRequired();

            entity.Property(e => e.Permissions)
                .IsRequired();

            entity.HasIndex(e => e.KeyHash)
                .IsUnique();
        });

        modelBuilder.Entity<WorkflowTask>(entity =>
        {
            entity.ToTable("WorkflowTasks");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.TaskType).HasConversion<string>().HasMaxLength(100).IsRequired();
            entity.Property(e => e.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(e => e.TriggeredBy).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.HasIndex(e => e.ScheduledAt);
        });

        modelBuilder.Entity<ConsentAuditEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Bucket).HasMaxLength(100).IsRequired();
            entity.Property(e => e.EmailHash).HasMaxLength(64).IsRequired();
            entity.Property(e => e.Permission).HasMaxLength(100).IsRequired();
            entity.Property(e => e.ActorId).HasMaxLength(100);
            entity.Property(e => e.IssuedBy).HasMaxLength(100);
            entity.Property(e => e.Action).HasMaxLength(40);
            entity.HasIndex(e => e.EmailHash);
            entity.HasIndex(e => e.ChangedAt);
            entity.HasIndex(e => new { e.Bucket, e.ChangedAt });
        });

        modelBuilder.Entity<BrandIdentity>(entity =>
        {
            entity.ToTable("BrandIdentities");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Name).HasMaxLength(100).IsRequired();
            entity.Property(e => e.Settings).IsRequired();
            entity.HasMany(e => e.BucketMappings).WithOne(b => b.BrandIdentity).HasForeignKey(b => b.BrandIdentityId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<BucketIdentity>(entity =>
        {
            entity.ToTable("BucketIdentities");
            entity.HasKey(e => e.Bucket);
            entity.Property(e => e.Bucket).HasMaxLength(100).IsRequired();
        });

        modelBuilder.Entity<SurveyResponse>(entity =>
        {
            entity.HasKey(response => response.AuditEntryId);
            entity.Property(response => response.Label).HasMaxLength(SurveyReason.MaxLabelLength);
            entity.HasOne<ConsentAuditEntry>().WithOne().HasForeignKey<SurveyResponse>(response => response.AuditEntryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SubmissionForm>(entity =>
        {
            entity.ToTable("NewsletterForms"); // Keep existing table name for backward compatibility
            entity.HasKey(e => e.Id);

            entity.Property(e => e.Name)
                .HasMaxLength(200)
                .IsRequired();

            entity.Property(e => e.Bucket)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(e => e.Permission)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(e => e.AllowedOrigins)
                .IsRequired();

            entity.Property(e => e.EncryptedApiToken)
                .IsRequired();

            entity.Property(e => e.ConsentText)
                .HasMaxLength(500);

            entity.Property(e => e.PrivacyPolicyUrl)
                .HasMaxLength(2000);
        });
    }
}
