using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Beacon.Core.Models;
using Beacon.Core.Security;
using Beacon.Core.Services;
using Beacon.Middleware;
using Beacon.Core.Validation;
using Beacon.Storage;
using Beacon.Tokens;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Api;

internal sealed record ObjectStorageTestRequest(
    string? Provider,
    string? Endpoint,
    string? Bucket,
    string? Region,
    string? AccessKey,
    string? SecretKey);

public static class AdminEndpoints
{
    private const string PermissionTag = "Permission Management";
    private const string BucketTag = "Buckets";

    internal const int MaxBatchItems = 1000;
    internal const int MaxExpiryDays = 3650;
    internal const int MaxExportIdentities = 50_000;
    internal const int MaxContactScan = 50_000;
    internal const int PreferenceLinkExpiryDays = 1;
    internal const int MaxPageSize = 1000;
    internal const int DefaultPageSize = 100;

    // The current list of supported languages as of right now

    private static readonly HashSet<string> _allowedThemes = ["system", "light", "dark"];
    private static readonly HashSet<string> _allowedFonts = ["Arial", "Helvetica", "Georgia", "Tahoma", "Verdana", "Trebuchet MS", "Courier New", "Inter", "Manrope"];
    private static readonly Regex _hexColour = new(@"^#[0-9a-fA-F]{6}$", RegexOptions.Compiled);
    private static readonly HashSet<string> _allowedLogoTypes = ["base64", "objectStorage", "url"];

    public static void MapAdminEndpoints(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api");
        api.MapGet("/buckets", ListBuckets)
            .WithOperationId("ListBuckets")
            .WithTags(BucketTag)
            .RequireAuthorization("BucketsRead")
            .WithSummary("List buckets")
            .WithDescription("Returns every bucket with its permissions and record counts. Use it to pick the bucket and permission for other calls.")
            .Produces<BucketListResponse>(StatusCodes.Status200OK)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status403Forbidden);

        api.MapPost("/consent/override", OverrideConsent)
            .WithOperationId("OverrideConsent")
            .WithTags(PermissionTag)
            .RequireAuthorization("ConsentWrite")
            .WithSummary("Set consent")
            .WithDescription("Sets the consent of one email for one permission. Use it to sync consent changes from your CRM or ERP. Repeated requests change nothing.")
            .Produces<ApiMessage>(StatusCodes.Status200OK)
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status403Forbidden)
            .Produces<ApiError>(StatusCodes.Status409Conflict);

        api.MapPost("/suppressions", SetSuppressions)
            .WithOperationId("SetSuppressions")
            .WithTags(PermissionTag)
            .RequireAuthorization("ConsentWrite")
            .RequireRateLimiting("batch")
            .WithSummary("Suppress emails in every bucket")
            .WithDescription($"Sets or lifts a suppression for up to {MaxBatchItems} emails in one call. A suppressed email checks as opted out in every bucket, including buckets created later. Per-bucket consent changes do not lift a suppression.")
            .Produces<SetSuppressionsResponse>(StatusCodes.Status200OK)
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status403Forbidden)
            .Produces<ApiError>(StatusCodes.Status409Conflict);

        api.MapPost("/consent/override/batch", OverrideConsentBatch)
            .WithOperationId("OverrideConsentBatch")
            .WithTags(PermissionTag)
            .RequireAuthorization("ConsentWrite")
            .RequireRateLimiting("batch")
            .WithSummary("Set consent in bulk")
            .WithDescription($"Sets up to {MaxBatchItems} consents in one call. All changes are saved together or not at all; a later item wins for the same email and permission.")
            .Produces<OverrideConsentBatchResponse>(StatusCodes.Status200OK)
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status403Forbidden)
            .Produces<ApiError>(StatusCodes.Status409Conflict);

        api.MapPost("/tokens/generate", GenerateToken)
            .WithOperationId("GenerateToken")
            .WithTags(PermissionTag)
            .RequireAuthorization("TokensWrite")
            .WithSummary("Create preference links")
            .WithArrayBodyLimit(MaxBatchItems)
            .WithDescription("Creates personal preference links and saves the given consent for each email. Every call issues new links and can send a double opt-in confirmation email.")
            .Produces<GenerateTokensResponse>(StatusCodes.Status200OK)
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status403Forbidden)
            .Produces<ApiError>(StatusCodes.Status409Conflict);

        api.MapGet("/bucket/{bucket}/records", GetAllBucketRecords)
            .WithOperationId("GetAllBucketRecords")
            .WithParameterExample("limit", 100)
            .WithTags(BucketTag)
            .RequireAuthorization("ConsentExport")
            .RequireRateLimiting("records")
            .WithSummary("List consent records")
            .WithDescription("Returns one page of the contacts of a bucket with email, name and consent per permission. Pass `next` as `after` to fetch the next page. `totalRecords` of List buckets contains the record count.")
            .Produces<BucketRecordsResponse>(StatusCodes.Status200OK)
            .Produces<ApiError>(StatusCodes.Status400BadRequest)
            .Produces<ApiError>(StatusCodes.Status401Unauthorized)
            .Produces<ApiError>(StatusCodes.Status403Forbidden);


        // Management APIs (excluded from public OpenAPI docs)
        routes.MapGet("/api/admin/buckets", GetBuckets)
            .RequireAuthorization("BucketsRead")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/buckets/{bucket}", GetBucketDetails)
            .RequireAuthorization("BucketsRead")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/buckets/{bucket}/records", GetBucketRecords)
            .RequireAuthorization("ConsentRead")
            .RequireRateLimiting("records")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/archive", ArchiveBucket)
            .RequireAuthorization("BucketsWrite")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/unarchive", UnarchiveBucket)
            .RequireAuthorization("BucketsWrite")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/permissions", AddBucketPermission)
            .RequireAuthorization("BucketsWrite")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/buckets/{bucket}", DeleteBucket)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/buckets/{bucket}/records/{emailHash}", DeleteRecord)
            .RequireAuthorization("ConsentWrite")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/records/{emailHash}/preference-link", CreatePreferenceLink)
            .RequireAuthorization("ConsentWrite")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/buckets/{bucket}/permissions/{permission}", DeletePermission)
            .RequireAuthorization("BucketsWrite")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/check-email", CheckEmailExists)
            .RequireAuthorization("ConsentRead")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/identities", GetIdentities)
            .RequireAuthorization("ConsentRead")
            .RequireRateLimiting("records")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/identities/{emailHash}", GetIdentityDetails)
            .RequireAuthorization("ConsentRead")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/identities/{emailHash}", DeleteIdentity)
            .RequireAuthorization("ConsentWrite")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/identities/delete", DeleteIdentities)
            .RequireAuthorization("ConsentWrite")
            .ExcludeFromDescription();

        routes.MapPut("/api/admin/identities/{emailHash}/suppression", SetIdentitySuppression)
            .RequireAuthorization("ConsentWrite")
            .ExcludeFromDescription();

        routes.MapPut("/api/admin/identities/{emailHash}/name", UpdateIdentityName)
            .RequireAuthorization("ConsentWrite")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/identities/export", ExportIdentities)
            .RequireAuthorization("ConsentExport")
            .RequireRateLimiting("export")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/override", BatchOverrideConsent)
            .RequireAuthorization("ConsentWrite")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/webhooks/buckets", GetWebhookBuckets)
            .RequireAuthorization("WebhooksRead")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/webhooks/errors", GetAllWebhookErrors)
            .RequireAuthorization("WebhooksRead")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/buckets/{bucket}/webhook", GetWebhookConfig)
            .RequireAuthorization("WebhooksRead")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/webhook", SaveWebhookConfig)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/webhooks", GetWebhooks)
            .RequireAuthorization("WebhooksRead")
            .ExcludeFromDescription();

        routes.MapPut("/api/admin/buckets/{bucket}/webhook/enabled", SetWebhookEnabled)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/webhook/secret", RotateWebhookSecret)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/buckets/{bucket}/webhook", DeleteWebhookConfig)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/buckets/{bucket}/webhook/errors", GetWebhookErrors)
            .RequireAuthorization("WebhooksRead")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/buckets/{bucket}/webhook/errors/{id}", DeleteWebhookError)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/buckets/{bucket}/webhook/errors", ClearWebhookErrors)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/events", StreamEvents)
            .RequireAuthorization()
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/settings", GetSystemConfiguration)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPut("/api/admin/settings", SaveSystemConfiguration)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/email-queue/status", GetEmailQueueStatus)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/email-queue/resume", ResumeEmailQueue)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/settings/object-storage/test", TestObjectStorageConnection)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/cache", FlushCache)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/cache/stats", GetCacheStats)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/database/optimize", GetDatabaseOptimization)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/database/optimize", RunDatabaseOptimization)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/buckets/{bucket}/options", GetBucketOptions)
            .RequireAuthorization("BucketsRead")
            .ExcludeFromDescription();

        routes.MapPut("/api/admin/buckets/{bucket}/options", SaveBucketOptions)
            .RequireAuthorization("BucketsWrite")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/tokens/export", ExportBucketTokens)
            .RequireAuthorization("Admin")
            .RequireRateLimiting("export")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/buckets/{bucket}/records/export", ExportBucketRecords)
            .RequireAuthorization("ConsentExport")
            .RequireRateLimiting("export")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/data-policies/tasks", GetWorkflowTasks)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/data-policies/run", TriggerDataPolicies)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/data-policies/tasks/{id}/records", GetWorkflowTaskRecords)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/data-policies/tasks/{id}/approve", ApproveWorkflowTask)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/data-policies/tasks/{id}/reject", RejectWorkflowTask)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/audit", GetAuditLog)
            .RequireAuthorization("AuditRead")
            .ExcludeFromDescription();

        routes.MapGet("/api/admin/brand-identities", GetBrandIdentities)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/brand-identities", CreateBrandIdentity)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPut("/api/admin/brand-identities/{id:int}", UpdateBrandIdentity)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapDelete("/api/admin/brand-identities/{id:int}", DeleteBrandIdentity)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPut("/api/admin/brand-identities/{id:int}/buckets", AssignBrandIdentityBuckets)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();

        routes.MapPost("/api/admin/assets/logo", UploadLogo)
            .RequireAuthorization("Admin")
            .ExcludeFromDescription();
    }

    private static async Task<IResult> OverrideConsent(
        HttpContext context,
        [FromBody] OverrideConsentRequest request,
        [FromServices] ConsentService consentService,
        [FromServices] IConsentRepository consentRepository,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] EmailHasher emailHasher,
        [FromServices] AdminNotificationService notifications,
        ILogger<Program> logger)
    {
        if (ValidateOverride(request, out var status) is { } invalid)
            return Results.BadRequest(invalid);

        if (await bucketRepository.IsArchivedAsync(request.Bucket.Trim().ToLowerInvariant()))
            return ApiError.Conflict(ApiErrorCode.BucketArchived, "Bucket is archived. Unarchive it to change consent.");

        var emailHash = emailHasher.Hash(request.Email);
        logger.LogInformation(
            "Processing consent override: bucket={Bucket}, id={EmailId}, permission={Permission}, status={Status}, timestamp={Timestamp}",
            request.Bucket,
            emailHash[..12],
            request.Permission,
            status,
            DateTime.UtcNow);

        var customFieldsJson = SerializeCustomFields(request.CustomFields);
        var actorId = context.User.Identity?.Name;

        try
        {
            await consentService.OverrideAsync(request.Bucket, request.Email, request.Permission, status, customFieldsJson, actorId, name: request.Name);

            await TriggerWebhookSafe(webhookService, consentRepository, logger, request.Bucket, request.Email, emailHash, customFieldsJson);
            await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(request.Bucket));

            return Results.Ok(new ApiMessage("Consent updated"));
        }
        catch (DbUpdateException ex) when (ConsentRepository.IsUniqueConstraintViolation(ex))
        {
            logger.LogWarning("Write conflict during consent override for bucket={Bucket}, id={EmailId}, permission={Permission}", request.Bucket, emailHash[..12], request.Permission);
            return WriteConflict();
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Database update error during consent override for bucket={Bucket}, id={EmailId}, permission={Permission}", request.Bucket, emailHash[..12], request.Permission);
            return ApiError.ServerError();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An unexpected error occurred during consent override for bucket={Bucket}, id={EmailId}, permission={Permission}", request.Bucket, emailHash[..12], request.Permission);
            return ApiError.ServerError();
        }
    }

    private static async Task<IResult> OverrideConsentBatch(
        HttpContext context,
        [FromBody] OverrideConsentBatchRequest request,
        [FromServices] ConsentService consentService,
        [FromServices] IConsentRepository consentRepository,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] EmailHasher emailHasher,
        [FromServices] AdminNotificationService notifications,
        ILogger<Program> logger)
    {
        if (request.Items is not { Count: > 0 } items)
            return ApiError.BadRequest(ApiErrorCode.InvalidRequest, "At least one item is required.");
        if (items.Count > MaxBatchItems)
            return ApiError.BadRequest(ApiErrorCode.TooManyItems, $"A batch accepts at most {MaxBatchItems} items. Split the request.");

        var statuses = new ConsentStatus[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            if (ValidateOverride(items[i], out statuses[i], i) is { } invalid)
                return Results.BadRequest(invalid);
        }

        var buckets = items.Select(item => item.Bucket.Trim().ToLowerInvariant()).ToList();
        foreach (var bucket in buckets.Distinct())
        {
            if (await bucketRepository.IsArchivedAsync(bucket))
                return ApiError.Conflict(ApiErrorCode.BucketArchived, "Bucket is archived. Unarchive it to change consent.", buckets.IndexOf(bucket));
        }

        var actorId = context.User.Identity?.Name;
        try
        {
            using var transaction = await consentService.BeginTransactionAsync();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                await consentService.OverrideAsync(item.Bucket, item.Email, item.Permission, statuses[i], SerializeCustomFields(item.CustomFields), actorId, name: item.Name);
            }
            await consentService.CommitTransactionAsync();
        }
        catch (DbUpdateException ex) when (ConsentRepository.IsUniqueConstraintViolation(ex))
        {
            logger.LogWarning("Write conflict during batch consent override: items={Count}", items.Count);
            return WriteConflict();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected error during batch consent override: items={Count}", items.Count);
            return ApiError.ServerError();
        }

        logger.LogInformation("Batch consent override: items={Count}, buckets={Buckets}", items.Count, string.Join(",", buckets.Distinct()));

        // One webhook per contact, sent with the committed permission snapshot.
        foreach (var item in request.Notify ? items.DistinctBy(item => (item.Bucket.Trim().ToLowerInvariant(), item.Email.Trim().ToLowerInvariant())) : [])
            await TriggerWebhookSafe(webhookService, consentRepository, logger, item.Bucket, item.Email, emailHasher.Hash(item.Email), SerializeCustomFields(item.CustomFields));
        foreach (var bucket in buckets.Distinct())
            await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(bucket));

        return Results.Ok(new OverrideConsentBatchResponse(items.Count));
    }

    private static async Task<IResult> SetSuppressions(
        HttpContext context,
        [FromBody] SetSuppressionsRequest request,
        [FromServices] IConsentRepository repository,
        [FromServices] IWebhookService webhookService,
        [FromServices] AdminNotificationService notifications,
        [FromServices] EmailHasher emailHasher,
        [FromServices] Encryptor encryptor,
        ILogger<Program> logger)
    {
        if (request.Items is not { Count: > 0 } items)
            return ApiError.BadRequest(ApiErrorCode.InvalidRequest, "At least one item is required.");
        if (items.Count > MaxBatchItems)
            return ApiError.BadRequest(ApiErrorCode.TooManyItems, $"A batch accepts at most {MaxBatchItems} items. Split the request.");
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is null)
                return Results.BadRequest(new ApiError(ApiErrorCode.InvalidRequest, "Item is required.", i));
            if (InputValidator.ValidateEmail(items[i].Email) is { IsValid: false } email)
                return Results.BadRequest(new ApiError(ApiErrorCode.InvalidEmail, email.Error, i));
            // An omitted value never lifts a suppression.
            if (items[i].Suppressed is null)
                return Results.BadRequest(new ApiError(ApiErrorCode.InvalidRequest, "Suppressed is required: true or false.", i));
        }

        var actorId = context.User.Identity?.Name;
        // A later item wins for the same email.
        var final = items.Select(i => (Hash: emailHasher.Hash(i.Email), Suppressed: i.Suppressed!.Value))
            .GroupBy(i => i.Hash).Select(g => g.Last()).ToList();
        var changed = new List<string>();
        try
        {
            using var transaction = await repository.BeginTransactionAsync();
            foreach (var group in final.GroupBy(i => i.Suppressed))
                changed.AddRange(await repository.SetSuppressedAsync(group.Select(i => i.Hash).ToList(), group.Key, ConsentSource.Api, actorId));
            await repository.CommitTransactionAsync();
        }
        catch (DbUpdateException ex) when (ConsentRepository.IsUniqueConstraintViolation(ex))
        {
            logger.LogWarning("Write conflict during suppression update: items={Count}", items.Count);
            return WriteConflict();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected error during suppression update: items={Count}", items.Count);
            return ApiError.ServerError();
        }

        logger.LogInformation("Suppression update: items={Count}, changed={Changed}", items.Count, changed.Count);
        foreach (var hash in request.Notify ? changed : [])
            await NotifySuppressionChangeAsync(hash, repository, webhookService, notifications, encryptor, logger);
        return Results.Ok(new SetSuppressionsResponse(changed.Count));
    }

    internal sealed record IdentitySuppressionRequest(bool? Suppressed);

    internal static async Task<IResult> SetIdentitySuppression(
        string emailHash,
        HttpContext context,
        [FromBody] IdentitySuppressionRequest request,
        [FromServices] IConsentRepository repository,
        [FromServices] IWebhookService webhookService,
        [FromServices] AdminNotificationService notifications,
        [FromServices] Encryptor encryptor,
        ILogger<Program> logger)
    {
        if (InputValidator.ValidateEmailHash(emailHash) is { IsValid: false } validation)
            return Results.BadRequest(new { error = validation.Error });

        if (request.Suppressed is not { } suppressed)
            return Results.BadRequest(new { error = "Suppressed is required: true or false." });

        var hash = emailHash.ToLowerInvariant();
        IReadOnlyList<string> changed;
        try
        {
            changed = await repository.SetSuppressedAsync([hash], suppressed, ConsentSource.Admin, context.User.Identity?.Name);
        }
        catch (DbUpdateException ex) when (ConsentRepository.IsUniqueConstraintViolation(ex))
        {
            // A concurrent request stored the same suppression and sends its webhook.
            return Results.Ok(new { suppressed });
        }
        if (changed.Count > 0)
        {
            logger.LogInformation("Identity suppression: id={EmailId}, suppressed={Suppressed}", hash[..Math.Min(12, hash.Length)], suppressed);
            await NotifySuppressionChangeAsync(hash, repository, webhookService, notifications, encryptor, logger);
        }
        return Results.Ok(new { suppressed });
    }

    // One consent webhook per bucket of the identity: the payload reports the effective status.
    internal static async Task NotifySuppressionChangeAsync(
        string hash,
        IConsentRepository repository,
        IWebhookService webhookService,
        AdminNotificationService notifications,
        Encryptor encryptor,
        ILogger logger)
    {
        try
        {
            if (await repository.GetIdentityDetailsAsync(hash) is not { } details)
                return;
            var email = details.EncryptedEmail is { Length: > 0 } encrypted ? encryptor.Decrypt(encrypted) : string.Empty;
            foreach (var bucket in details.Subscriptions.Select(s => s.Bucket).Distinct())
            {
                var records = await repository.GetByEmailAsync(bucket, hash);
                if (records.Count == 0)
                    continue;
                await webhookService.TriggerWebhookAsync(bucket, new WebhookTriggerData
                {
                    Bucket = bucket,
                    Email = email,
                    EmailHash = hash,
                    Permissions = records.Select(r => new PermissionState { Permission = r.Permission, Status = r.Status }).ToList()
                });
                await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(bucket));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Suppression webhook failed for id={EmailId}", hash[..Math.Min(12, hash.Length)]);
        }
    }

    // Null when the item is valid. Shared by the single and batch override endpoints.
    private static ApiError? ValidateOverride(OverrideConsentRequest? request, out ConsentStatus status, int? index = null)
    {
        status = default;
        if (request is null)
            return new ApiError(ApiErrorCode.InvalidRequest, "Item is required.", index);
        if (InputValidator.ValidateBucket(request.Bucket) is { IsValid: false } bucket)
            return new ApiError(ApiErrorCode.InvalidBucket, bucket.Error, index);
        if (InputValidator.ValidateEmail(request.Email) is { IsValid: false } email)
            return new ApiError(ApiErrorCode.InvalidEmail, email.Error, index);
        if (InputValidator.ValidatePermission(request.Permission) is { IsValid: false } permission)
            return new ApiError(ApiErrorCode.InvalidPermission, permission.Error, index);
        if (!ConsentStatusWire.TryParseSettable(request.Status, out status))
            return new ApiError(ApiErrorCode.InvalidStatus, $"Invalid status. Use '{ConsentStatusWire.OptedIn}' or '{ConsentStatusWire.OptedOut}'.", index);
        if (request.Name is { Length: > 250 })
            return new ApiError(ApiErrorCode.InvalidName, "Name must be 250 characters or fewer.", index);
        if (InputValidator.ValidateCustomFields(request.CustomFields) is { IsValid: false } customFields)
            return new ApiError(ApiErrorCode.InvalidCustomFields, customFields.Error, index);
        return null;
    }

    private static string? SerializeCustomFields(Dictionary<string, string>? customFields) =>
        customFields is { Count: > 0 } ? JsonSerializer.Serialize(customFields) : null;

    // Upsert retries exhausted: a concurrent request changed the same record on every attempt.
    private static IResult WriteConflict() =>
        ApiError.Conflict(ApiErrorCode.WriteConflict, "A concurrent request changed the same record. Retry the request.");

    private static async Task<IResult> BatchOverrideConsent(
        HttpContext httpContext,
        string bucket,
        [FromBody] BatchOverrideRequest request,
        [FromServices] ConsentService consentService,
        [FromServices] IConsentRepository consentRepository,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] EmailHasher emailHasher,
        [FromServices] AdminNotificationService notifications,
        ILogger<Program> logger)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        if (await bucketRepository.IsArchivedAsync(bucket.Trim().ToLowerInvariant()))
        {
            return Results.Conflict(new { error = "Bucket is archived" });
        }

        var emailValidation = InputValidator.ValidateEmail(request.Email);
        if (!emailValidation.IsValid)
        {
            return Results.BadRequest(new { error = emailValidation.Error });
        }

        if (request.Permissions is null || request.Permissions.Count == 0)
        {
            return Results.BadRequest(new { error = "At least one permission is required" });
        }

        if (request.Name != null && request.Name.Length > 250)
            return Results.BadRequest(new { error = "Name must be 250 characters or less." });

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        var emailHash = emailHasher.Hash(request.Email);

        string? customFieldsJson = request.CustomFields is { Count: > 0 }
            ? JsonSerializer.Serialize(request.CustomFields)
            : null;

        var actorId = httpContext.User.Identity?.Name;
        var effectiveName = string.IsNullOrWhiteSpace(request.Name) ? null : request.Name.Trim();

        try
        {
            using var transaction = await consentService.BeginTransactionAsync();

            foreach (var (permission, status) in request.Permissions)
            {
                if (!ConsentStatusWire.TryParseSettable(status, out var consentStatus))
                {
                    return Results.BadRequest(new { error = $"Invalid status '{status}' for permission '{permission}'" });
                }

                await consentService.OverrideAsync(normalizedBucket, request.Email, permission, consentStatus, customFieldsJson, actorId, name: effectiveName);
            }

            await consentService.CommitTransactionAsync();

            logger.LogInformation(
                "Batch consent override: bucket={Bucket}, id={EmailId}, permissions={Permissions}, timestamp={Timestamp}",
                normalizedBucket,
                emailHash[..12],
                string.Join(",", request.Permissions.Select(p => $"{p.Key}:{p.Value}")),
                DateTime.UtcNow);

            // Fire one webhook with full permission snapshot
            await TriggerWebhookSafe(webhookService, consentRepository, logger, normalizedBucket, request.Email, emailHash, customFieldsJson);
            await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(normalizedBucket));

            return Results.Ok(new { message = "Consent updated" });
        }
        catch (DbUpdateException ex) when (ConsentRepository.IsUniqueConstraintViolation(ex))
        {
            return WriteConflict();
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Database update error during batch consent override for bucket={Bucket}", normalizedBucket);
            return ApiError.ServerError();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unexpected error during batch consent override for bucket={Bucket}", normalizedBucket);
            return ApiError.ServerError();
        }
    }

    private static async Task<IResult> GenerateToken(
        HttpContext context,
        [FromBody] List<GenerateTokenRequest> requests,
        [FromServices] TokenGenerator generator,
        [FromServices] ConsentService consentService,
        [FromServices] IConsentRepository consentRepository,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] EmailHasher emailHasher,
        [FromServices] AdminNotificationService notifications,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] EmailQueueRepository emailQueueRepo,
        [FromServices] BucketOptionsRepository bucketOptionsRepo,
        [FromServices] Encryptor encryptor,
        [FromServices] Beacon.Core.Services.InstanceOptions instanceOptions,
        [FromServices] Beacon.Storage.EmailDispatchTrigger emailDispatchTrigger,
        ILogger<Program> logger)
    {
        var linkBase = !string.IsNullOrEmpty(instanceOptions.PublicUrl)
            ? instanceOptions.PublicUrl.TrimEnd('/')
            : $"{context.Request.Scheme}://{context.Request.Host}";
        if (requests is not { Count: > 0 })
            return ApiError.BadRequest(ApiErrorCode.InvalidRequest, "At least one object is required.");
        if (requests.Count > MaxBatchItems)
            return ApiError.BadRequest(ApiErrorCode.TooManyItems, $"A request accepts at most {MaxBatchItems} objects. Split the request.");

        // Validate all requests upfront before processing any
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            if (request is null)
                return ApiError.BadRequest(ApiErrorCode.InvalidRequest, "Item is required.", i);

            var bucketValidation = InputValidator.ValidateBucket(request.Bucket);
            if (!bucketValidation.IsValid)
                return ApiError.BadRequest(ApiErrorCode.InvalidBucket, bucketValidation.Error, i);

            var emailValidation = InputValidator.ValidateEmail(request.Email);
            if (!emailValidation.IsValid)
                return ApiError.BadRequest(ApiErrorCode.InvalidEmail, emailValidation.Error, i);

            if (request.Permissions is null || request.Permissions.Count == 0)
                return ApiError.BadRequest(ApiErrorCode.InvalidPermission, "At least one permission is required", i);

            var permissionsValidation = InputValidator.ValidatePermissions(request.Permissions.Keys.ToArray());
            if (!permissionsValidation.IsValid)
                return ApiError.BadRequest(ApiErrorCode.InvalidPermission, permissionsValidation.Error, i);

            if (!string.IsNullOrEmpty(request.Language) && !Beacon.Localization.FormLocalization.SupportedLanguages.Contains(request.Language.ToLowerInvariant()))
                return ApiError.BadRequest(ApiErrorCode.InvalidLanguage, $"Unsupported language code '{request.Language}'. Supported languages are: {string.Join(", ", Beacon.Localization.FormLocalization.SupportedLanguages)}", i);

            if (request.ExpiryDays is < 1 or > MaxExpiryDays)
                return ApiError.BadRequest(ApiErrorCode.InvalidExpiry, $"expiryDays must be between 1 and {MaxExpiryDays}.", i);

            if (request.Name is { Length: > 250 })
                return ApiError.BadRequest(ApiErrorCode.InvalidName, "Name must be 250 characters or fewer.", i);

            var customFieldsValidation = InputValidator.ValidateCustomFields(request.CustomFields);
            if (!customFieldsValidation.IsValid)
                return ApiError.BadRequest(ApiErrorCode.InvalidCustomFields, customFieldsValidation.Error, i);

            if (await bucketRepository.IsArchivedAsync(request.Bucket.Trim().ToLowerInvariant()))
                return ApiError.Conflict(ApiErrorCode.BucketArchived, "Bucket is archived. Unarchive it to issue links.", i);
        }

        var config = configService.Get();
        var responses = new List<GenerateTokenResponse>(requests.Count);
        var actorId = context.User.Identity?.Name;

        try
        {
            foreach (var request in requests)
            {
                var normalizedBucket = request.Bucket.Trim().ToLowerInvariant();
                var emailHash = emailHasher.Hash(request.Email);
                var permissionNames = request.Permissions!.Keys.ToArray();

                var doubleOptInActive = !request.SkipConfirmationEmail
                    && await DoubleOptIn.IsActiveAsync(instanceOptions, config, bucketOptionsRepo, normalizedBucket);

                using var transaction = await consentService.BeginTransactionAsync();

                var tokenOptions = new Tokens.GenerateTokenRequest
                {
                    AllowReplay = request.AllowReplay,
                    ExpiryDays = request.ExpiryDays,
                    Language = string.IsNullOrEmpty(request.Language)
                        ? config.DefaultLanguage
                        : request.Language
                };

                var token = generator.Generate(request.Bucket, request.Email, permissionNames, tokenOptions, context.User.Identity?.Name);

                // Serialize custom fields to JSON for storage
                string? customFieldsJson = request.CustomFields is { Count: > 0 }
                    ? JsonSerializer.Serialize(request.CustomFields)
                    : null;

                // Create/update consent records with specified states.
                // When double opt-in is active, opted-in permissions are stored as PendingConfirmation until the user clicks the confirmation link.
                var hasChanges = false;
                foreach (var (permission, optedIn) in request.Permissions)
                {
                    var status = (optedIn && doubleOptInActive) ? ConsentStatus.PendingConfirmation : (optedIn ? ConsentStatus.OptedIn : ConsentStatus.OptedOut);

                    if (request.SkipPermissionUpdate)
                    {
                        // Only insert if record doesn't exist, preserving existing user preferences
                        var created = await consentService.EnsureAsync(request.Bucket, request.Email, permission, status, customFieldsJson,
                            source: ConsentSource.Api, actorId: actorId, name: request.Name);
                        if (created) hasChanges = true;
                    }
                    else
                    {
                        // Always upsert (insert or update)
                        await consentService.OverrideAsync(request.Bucket, request.Email, permission, status, customFieldsJson, actorId,
                            source: ConsentSource.Api, name: request.Name);
                        hasChanges = true;
                    }
                }

                // Enqueue confirmation emails inside the transaction so that consent records
                // and queue entries are committed atomically. A failure here rolls back both.
                if (doubleOptInActive)
                {
                    var optedInPermissions = request.Permissions.Where(p => p.Value).Select(p => p.Key).ToList();
                    await DoubleOptIn.EnqueueAsync(emailQueueRepo, encryptor, DoubleOptIn.BaseUrl(instanceOptions, context), config.PerPermissionEmail,
                        normalizedBucket, request.Email, emailHash, optedInPermissions, tokenOptions.Language);

                    if (optedInPermissions.Count > 0)
                        logger.LogInformation(
                            "Email queue: confirmation email(s) enqueued (bucket={Bucket}, id={EmailId}, permissions={Permissions}, perPermission={PerPermission})",
                            normalizedBucket, emailHash[..12], string.Join(",", optedInPermissions), config.PerPermissionEmail);
                }

                await consentService.CommitTransactionAsync();

                // Wake the email queue worker immediately if emails were just enqueued,
                // rather than waiting for the next cron tick.
                if (doubleOptInActive)
                    emailDispatchTrigger.Signal();

                if (hasChanges)
                {
                    await TriggerWebhookSafe(webhookService, consentRepository, logger, request.Bucket, request.Email, emailHash, customFieldsJson);
                    await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(request.Bucket));
                }

                logger.LogInformation(
                    "Token generated: bucket={Bucket}, id={EmailId}, permissions={Permissions}, allowReplay={AllowReplay}, expiryDays={ExpiryDays}, skipUpdate={SkipUpdate}, doubleOptIn={DoubleOptIn}, timestamp={Timestamp}",
                    request.Bucket,
                    emailHash[..12],
                    string.Join(",", request.Permissions.Select(p => $"{p.Key}:{(p.Value ? "in" : "out")}")),
                    request.AllowReplay,
                    request.ExpiryDays,
                    request.SkipPermissionUpdate,
                    doubleOptInActive,
                    DateTime.UtcNow);

                var url = $"{linkBase}/u/{token}";
                responses.Add(new GenerateTokenResponse
                {
                    Token = token,
                    DoubleOptIn = doubleOptInActive,
                    Url = url,
                    ListUnsubscribe = $"<{url}/one-click>"
                });
            }

            return Results.Ok(new GenerateTokensResponse(responses));
        }
        catch (DbUpdateException ex) when (ConsentRepository.IsUniqueConstraintViolation(ex))
        {
            logger.LogWarning("Write conflict during token generation");
            return WriteConflict();
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Database update error during token generation");
            return ApiError.ServerError();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "An unexpected error occurred during token generation");
            return ApiError.ServerError();
        }
    }

    private static async Task<IResult> GetBuckets(
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository) =>
        Results.Ok(await LoadBucketsAsync(repository, bucketRepository));

    private static async Task<IResult> ListBuckets(
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository) =>
        Results.Ok(new BucketListResponse(await LoadBucketsAsync(repository, bucketRepository)));

    // Buckets with records plus buckets defined without records, permissions merged from both sources.
    private static async Task<IReadOnlyList<BucketSummary>> LoadBucketsAsync(IConsentRepository repository, BucketRepository bucketRepository)
    {
        var buckets = await repository.GetBucketsAsync();
        var explicitBucketNames = await bucketRepository.GetAllBucketNamesAsync();
        var allExplicitPerms = await bucketRepository.GetAllPermissionsGroupedAsync();
        var archivedBuckets = await bucketRepository.GetArchivedBucketsAsync();
        var result = new List<BucketSummary>();
        var seen = new HashSet<string>();

        foreach (var b in buckets)
        {
            seen.Add(b.Name);
            var explicitPerms = allExplicitPerms.TryGetValue(b.Name, out var ep) ? ep : [];
            var mergedPerms = b.Permissions.Union(explicitPerms).OrderBy(p => p).ToList();
            result.Add(new BucketSummary(b.Name, b.TotalRecords, b.TotalConsents, b.OptedInConsents, b.TotalConsents - b.OptedInConsents, mergedPerms, archivedBuckets.Contains(b.Name)));
        }

        foreach (var name in explicitBucketNames.Where(n => !seen.Contains(n)))
        {
            var explicitPerms = allExplicitPerms.TryGetValue(name, out var ep) ? ep : (IReadOnlyList<string>)[];
            result.Add(new BucketSummary(name, 0, 0, 0, 0, explicitPerms, archivedBuckets.Contains(name)));
        }

        return result.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
    }

    private static async Task<IResult> GetBucketDetails(
        string bucket,
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] BrandIdentityService brandService)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        var details = await repository.GetBucketDetailsAsync(normalizedBucket);
        var explicitPerms = await bucketRepository.GetPermissionsAsync(normalizedBucket);
        var mergedPerms = details.Permissions.Union(explicitPerms).OrderBy(p => p).ToList();
        var isArchived = await bucketRepository.IsArchivedAsync(normalizedBucket);

        // Include explicit-only permissions in stats with zero counts
        var statsDict = details.Stats.ToDictionary(s => s.Permission);
        var mergedStats = mergedPerms.Select(p => statsDict.TryGetValue(p, out var s) ? s : new PermissionStats { Permission = p, OptedIn = 0, OptedOut = 0 }).ToList();

        var identity = await brandService.GetForBucketAsync(normalizedBucket);
        object? brandIdentity = null;
        if (!identity.IsDefault)
        {
            string? accent = null;
            try { accent = JsonSerializer.Deserialize<BrandIdentitySettings>(identity.Settings)?.PrimaryAccent; }
            catch (JsonException) { accent = null; }
            brandIdentity = new { name = identity.Name, accent };
        }

        return Results.Ok(new
        {
            name = details.Name,
            permissions = mergedPerms,
            stats = mergedStats,
            isArchived,
            brandIdentity
        });
    }

    private static async Task<IResult> GetBucketRecords(
        string bucket,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDir = null,
        [FromQuery] string? search = null,
        [FromQuery] string? searchType = null,
        [FromServices] IConsentRepository? repository = null,
        [FromServices] Encryptor? encryptor = null,
        CancellationToken ct = default)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 10;
        if (pageSize > 100) pageSize = 100;

        var normalizedBucket = bucket.Trim().ToLowerInvariant();

        searchType = ResolveSearchType(searchType, search);
        var contactSearch = !string.IsNullOrWhiteSpace(search) && searchType is "any" or "email" or "name";
        if (contactSearch || IsContactSort(sortBy))
            return await GetBucketRecordsSortedByContactAsync(normalizedBucket, page, pageSize, sortBy, sortDir, search, searchType, repository!, encryptor!, ct) is { } sorted
                ? Results.Ok(sorted)
                : TooManyContacts();

        var result = await repository!.GetBucketRecordsAsync(normalizedBucket, page, pageSize, sortBy, sortDir, search);

        // Decrypt emails and names for admin display
        foreach (var record in result.Records)
        {
            if (!string.IsNullOrEmpty(record.EncryptedEmail))
                try { record.Email = encryptor!.Decrypt(record.EncryptedEmail); } catch { }
            if (!string.IsNullOrEmpty(record.EncryptedName))
                try { record.Name = encryptor!.Decrypt(record.EncryptedName); } catch { }
        }

        return Results.Ok(new
        {
            records = result.Records,
            total = result.Total,
            page = result.Page,
            pageSize = result.PageSize
        });
    }

    private static IResult TooManyContacts() => Results.UnprocessableEntity(new ApiError(ApiErrorCode.TooManyRows,
        $"Sort and search by email or name support up to {MaxContactScan} subscribers. Search by subscriber ID, or export one bucket."));

    private static bool IsContactSort(string? sortBy) =>
        sortBy is not null && (sortBy.Equals("email", StringComparison.OrdinalIgnoreCase) || sortBy.Equals("name", StringComparison.OrdinalIgnoreCase));

    // Shorter hexadecimal text can be a name, such as "Ada".
    private static readonly Regex HashSearchPattern = new(@"^[a-f0-9]{8,64}$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    internal static string? ResolveSearchType(string? searchType, string? search) =>
        searchType == "any" && HashSearchPattern.IsMatch(search?.Trim() ?? "") ? "id" : searchType;

    private static bool MatchesContact(string? searchType, string? email, string? name, string hash, string pattern) =>
        searchType switch
        {
            "any" => MatchesWildcard(email, pattern) || MatchesWildcard(name, pattern),
            "email" => MatchesWildcard(email, pattern),
            "name" => MatchesWildcard(name, pattern),
            _ => MatchesWildcard(hash, pattern)
        };

    // Email and name are encrypted: load the bucket, decrypt, sort and page in memory. Null above MaxContactScan.
    internal static async Task<object?> GetBucketRecordsSortedByContactAsync(
        string bucket, int page, int pageSize, string? sortBy, string? sortDir, string? search, string? searchType,
        IConsentRepository repository, Encryptor encryptor, CancellationToken ct = default)
    {
        var (all, next) = await repository.GetBucketRecordsPageAsync(bucket, null, MaxContactScan, ct);
        if (next is not null) return null;

        foreach (var record in all)
        {
            record.Email = TryDecrypt(encryptor, record.EncryptedEmail);
            record.Name = TryDecrypt(encryptor, record.EncryptedName);
        }

        IEnumerable<EmailPermissions> filtered = all;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var searchLower = search.Trim().ToLowerInvariant();
            filtered = all.Where(r => MatchesContact(searchType, r.Email, r.Name, r.EmailHash, searchLower));
        }

        var ascending = sortDir?.ToLowerInvariant() == "asc";
        List<EmailPermissions> sorted;
        if (IsContactSort(sortBy))
        {
            Func<EmailPermissions, string> key = sortBy!.Equals("name", StringComparison.OrdinalIgnoreCase)
                ? r => r.Name ?? string.Empty
                : r => r.Email ?? string.Empty;
            // Records without a value sort last in both directions.
            var withValueFirst = filtered.OrderBy(r => key(r).Length == 0);
            sorted = (ascending
                ? withValueFirst.ThenBy(key, StringComparer.OrdinalIgnoreCase)
                : withValueFirst.ThenByDescending(key, StringComparer.OrdinalIgnoreCase)).ToList();
        }
        else
        {
            sorted = (ascending ? filtered.OrderBy(r => r.LastChanged) : filtered.OrderByDescending(r => r.LastChanged)).ToList();
        }

        return new
        {
            records = sorted.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            total = sorted.Count,
            page,
            pageSize
        };
    }

    private static async Task<IResult> DeleteBucket(
        string bucket,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] IWebhookService webhookService,
        ILogger<Program> logger)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();

        logger.LogInformation(
            "Bucket deletion: bucket={Bucket}, timestamp={Timestamp}",
            normalizedBucket,
            DateTime.UtcNow);

        try
        {
            using var transaction = await repository.BeginTransactionAsync();

            var deleted = await repository.DeleteBucketAsync(normalizedBucket);
            await bucketRepository.DeleteBucketAsync(normalizedBucket);

            await repository.CommitTransactionAsync();

            await RecordBucketChangeAsync(context, repository, webhookService, bucketRepository, normalizedBucket, BucketEventType.Deleted);
            return Results.Ok(new { message = "Bucket deleted", recordsDeleted = deleted });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error deleting bucket {Bucket}", normalizedBucket);
            return ApiError.ServerError();
        }
    }

    internal sealed record PreferenceLinkRequest(string? Language = null);

    // Issuer and browser binding hash are signed into the token; the client sets neither.
    internal static async Task<IResult> CreatePreferenceLink(
        string bucket,
        string emailHash,
        HttpContext context,
        [FromBody] PreferenceLinkRequest? request,
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] TokenGenerator generator,
        [FromServices] Encryptor encryptor)
    {
        var actor = context.User.Identity?.Name;
        if (string.IsNullOrEmpty(actor))
            return Results.Forbid();

        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
            return ApiError.BadRequest(ApiErrorCode.InvalidBucket, bucketValidation.Error);

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        if (await bucketRepository.IsArchivedAsync(normalizedBucket))
            return ApiError.Conflict(ApiErrorCode.BucketArchived, "Bucket is archived. Unarchive it to issue links.");

        var language = request?.Language?.ToLowerInvariant() ?? "en";
        if (!Beacon.Localization.FormLocalization.SupportedLanguages.Contains(language))
            return ApiError.BadRequest(ApiErrorCode.InvalidLanguage, $"Unsupported language code '{language}'.");

        var records = await repository.GetByEmailAsync(normalizedBucket, emailHash);
        var encryptedEmail = records.FirstOrDefault(r => r.EncryptedEmail is not null)?.EncryptedEmail;
        if (encryptedEmail is null)
            return Results.NotFound(new ApiError(ApiErrorCode.NotFound, "Record not found."));

        var details = await repository.GetBucketDetailsAsync(normalizedBucket);
        var permissions = details.Permissions
            .Union(await bucketRepository.GetPermissionsAsync(normalizedBucket))
            .Union(records.Select(r => r.Permission))
            .Order()
            .ToArray();

        // Generate a new assist secret for this token, which is used to verify the token on the client side without exposing the server's signing key. 
        var (assist, assistHash) = TokenGenerator.CreateAssistSecret();
        var token = generator.Generate(
            normalizedBucket,
            encryptor.Decrypt(encryptedEmail),
            permissions,
            new Beacon.Tokens.GenerateTokenRequest { ExpiryDays = PreferenceLinkExpiryDays, Language = language },
            actor,
            assistHash);
        return Results.Ok(new { token, assist });
    }

    private static async Task<IResult> DeleteRecord(
        string bucket,
        string emailHash,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] AdminNotificationService notifications,
        [FromServices] IWebhookService webhookService,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] Encryptor encryptor,
        ILogger<Program> logger)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        if (string.IsNullOrWhiteSpace(emailHash))
        {
            return Results.BadRequest(new { error = "Email hash is required" });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();

        logger.LogInformation(
            "Record deletion: bucket={Bucket}, id={EmailId}, timestamp={Timestamp}",
            normalizedBucket,
            emailHash[..Math.Min(12, emailHash.Length)],
            DateTime.UtcNow);

        var erased = await repository.GetByEmailAsync(normalizedBucket, emailHash);
        int deleted;
        using (await repository.BeginTransactionAsync())
        {
            deleted = await repository.DeleteRecordAsync(normalizedBucket, emailHash, context.User.Identity?.Name);
            // An email without records checks as opted in: the last deleted record leaves a suppression.
            if (deleted > 0 && await repository.GetIdentityDetailsAsync(emailHash) is null)
                await repository.SetSuppressedAsync([emailHash], true, ConsentSource.Erasure, context.User.Identity?.Name);
            await repository.CommitTransactionAsync();
        }
        await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(normalizedBucket));
        await SendErasureNoticeAsync(webhookService, configService.Get(), encryptor, logger, normalizedBucket, emailHash, erased);

        return Results.Ok(new { message = "Record deleted", permissionsDeleted = deleted });
    }

    internal static async Task SendErasureNoticeAsync(
        IWebhookService webhookService,
        SystemConfig config,
        Encryptor encryptor,
        ILogger logger,
        string bucket,
        string emailHash,
        IReadOnlyList<ConsentRecord> erased)
    {
        if (!config.ErasureNoticeEnabled || erased.Count == 0) return;
        try
        {
            var encryptedEmail = erased.FirstOrDefault(r => r.EncryptedEmail is not null)?.EncryptedEmail;
            await webhookService.TriggerWebhookAsync(bucket, new WebhookTriggerData
            {
                Bucket = bucket,
                Email = config.ErasureNoticeIncludeEmail && encryptedEmail is not null ? encryptor.Decrypt(encryptedEmail) : string.Empty,
                EmailHash = emailHash,
                Permissions = erased.Select(r => new PermissionState { Permission = r.Permission, Status = ConsentStatus.OptedOut }).ToList()
            });
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Erasure notice failed for bucket {Bucket}", bucket);
        }
    }

    private static async Task<IResult> DeletePermission(
        string bucket,
        string permission,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] AdminNotificationService notifications,
        [FromServices] IWebhookService webhookService,
        ILogger<Program> logger)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var permissionValidation = InputValidator.ValidatePermission(permission);
        if (!permissionValidation.IsValid)
        {
            return Results.BadRequest(new { error = permissionValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        var normalizedPermission = permission.Trim().ToLowerInvariant().Replace(' ', '_');

        logger.LogInformation(
            "Permission deletion: bucket={Bucket}, permission={Permission}, timestamp={Timestamp}",
            normalizedBucket,
            normalizedPermission,
            DateTime.UtcNow);

        try
        {
            using var transaction = await repository.BeginTransactionAsync();

            var deleted = await repository.DeletePermissionAsync(normalizedBucket, normalizedPermission);
            await bucketRepository.RemovePermissionAsync(normalizedBucket, normalizedPermission);

            await repository.CommitTransactionAsync();

            await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(normalizedBucket));
            await RecordBucketChangeAsync(context, repository, webhookService, bucketRepository, normalizedBucket, BucketEventType.PermissionRemoved, normalizedPermission);

            return Results.Ok(new { message = "Permission deleted", recordsDeleted = deleted });
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error deleting permission {Permission} from bucket {Bucket}", normalizedPermission, normalizedBucket);
            return ApiError.ServerError();
        }
    }

    private static async Task<IResult> ArchiveBucket(
        string bucket,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] IWebhookService webhookService,
        ILogger<Program> logger)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();

        logger.LogInformation(
            "Bucket archived: bucket={Bucket}, timestamp={Timestamp}",
            normalizedBucket,
            DateTime.UtcNow);

        if (await bucketRepository.ArchiveAsync(normalizedBucket))
            await RecordBucketChangeAsync(context, repository, webhookService, bucketRepository, normalizedBucket, BucketEventType.Archived);
        return Results.Ok(new { success = true });
    }

    private static async Task<IResult> UnarchiveBucket(
        string bucket,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] IWebhookService webhookService,
        ILogger<Program> logger)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();

        logger.LogInformation(
            "Bucket unarchived: bucket={Bucket}, timestamp={Timestamp}",
            normalizedBucket,
            DateTime.UtcNow);

        if (await bucketRepository.UnarchiveAsync(normalizedBucket))
            await RecordBucketChangeAsync(context, repository, webhookService, bucketRepository, normalizedBucket, BucketEventType.Unarchived);
        return Results.Ok(new { success = true });
    }

    private static async Task<IResult> AddBucketPermission(
        string bucket,
        [FromBody] AddPermissionRequest request,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] IWebhookService webhookService,
        ILogger<Program> logger)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        if (string.IsNullOrWhiteSpace(request.Permission))
        {
            return Results.BadRequest(new { error = "Permission name is required" });
        }

        var permissionValidation = InputValidator.ValidatePermission(request.Permission);
        if (!permissionValidation.IsValid)
        {
            return Results.BadRequest(new { error = permissionValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        var normalizedPermission = request.Permission.Trim().ToLowerInvariant().Replace(' ', '_');

        var added = await bucketRepository.AddPermissionAsync(normalizedBucket, normalizedPermission);
        if (!added)
        {
            return Results.Conflict(new { error = "Permission already exists in this bucket" });
        }

        logger.LogInformation(
            "Permission added: bucket={Bucket}, permission={Permission}, timestamp={Timestamp}",
            normalizedBucket,
            normalizedPermission,
            DateTime.UtcNow);

        await RecordBucketChangeAsync(context, repository, webhookService, bucketRepository, normalizedBucket, BucketEventType.PermissionAdded, normalizedPermission);
        return Results.Ok(new { success = true });
    }

    // One write path for bucket changes: audit entry, then webhook.
    private static async Task RecordBucketChangeAsync(HttpContext context, IConsentRepository repository, IWebhookService webhookService, BucketRepository bucketRepository, string bucket, string type, string? permission = null)
    {
        await repository.AddConfigurationAuditAsync(bucket, type, permission, context.User.Identity?.Name);
        await webhookService.TriggerBucketEventAsync(new BucketChangedEvent(
            type, bucket, await bucketRepository.GetPermissionsAsync(bucket), await bucketRepository.IsArchivedAsync(bucket), DateTime.UtcNow)
        { Permission = permission });
    }

    private static async Task<IResult> CheckEmailExists(
        string bucket,
        [FromBody] CheckEmailRequest request,
        [FromServices] IConsentRepository repository,
        [FromServices] EmailHasher emailHasher)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var emailValidation = InputValidator.ValidateEmail(request.Email);
        if (!emailValidation.IsValid)
        {
            return Results.BadRequest(new { error = emailValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var hash = emailHasher.Hash(normalizedEmail);

        var exists = await repository.EmailExistsInBucketAsync(normalizedBucket, hash);

        return Results.Ok(new { exists });
    }

    private static async Task<IResult> GetAllBucketRecords(
        [System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxBucketLength), System.ComponentModel.DataAnnotations.RegularExpression(InputValidator.NamePattern)] string bucket,
        [System.ComponentModel.Description("Page size. Defaults to 100."), System.ComponentModel.DataAnnotations.Range(1, MaxPageSize)] int? limit,
        [System.ComponentModel.Description("Cursor from the `next` field of the previous page."), System.ComponentModel.DataAnnotations.Length(64, 64), System.ComponentModel.DataAnnotations.RegularExpression("^[a-fA-F0-9]{64}$")] string? after,
        [FromServices] IConsentRepository repository,
        [FromServices] Encryptor encryptor,
        CancellationToken ct)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
            return ApiError.BadRequest(ApiErrorCode.InvalidBucket, bucketValidation.Error);
        if (limit is < 1 or > MaxPageSize)
            return ApiError.BadRequest(ApiErrorCode.InvalidLimit, $"limit must be between 1 and {MaxPageSize}.");
        if (after is not null && !InputValidator.ValidateEmailHash(after).IsValid)
            return ApiError.BadRequest(ApiErrorCode.InvalidCursor, "after must be the `next` value of a previous page.");

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        var page = await repository.GetBucketRecordsPageAsync(normalizedBucket, after, limit ?? DefaultPageSize, ct);

        foreach (var record in page.Records)
        {
            record.Email = TryDecrypt(encryptor, record.EncryptedEmail);
            record.Name = TryDecrypt(encryptor, record.EncryptedName);
        }

        return Results.Ok(new BucketRecordsResponse(normalizedBucket, page.Records, page.Next));
    }

    // Webhook endpoints

    private static async Task<IResult> GetWebhookBuckets(
        [FromServices] IWebhookService webhookService)
    {
        var bucketNames = await webhookService.GetWebhookBucketsAsync();
        return Results.Ok(bucketNames);
    }

    private static async Task<IResult> GetWebhookConfig(
        string bucket,
        HttpContext context,
        [FromServices] IWebhookService webhookService)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var config = await webhookService.GetWebhookConfigAsync(bucket.Trim().ToLowerInvariant());
        if (config == null)
        {
            return Results.Ok(new { configured = false });
        }

        var headersDict = !string.IsNullOrEmpty(config.EncryptedHeaders)
            ? JsonSerializer.Deserialize<Dictionary<string, string>>(config.EncryptedHeaders)
            : new Dictionary<string, string>();

        // Headers and URL can hold downstream credentials; only admins (who can write them) see them.
        var reveal = context.User.IsInRole("admin");
        if (!reveal && headersDict != null)
            headersDict = headersDict.ToDictionary(h => h.Key, _ => "********");

        return Results.Ok(new
        {
            configured = true,
            url = reveal ? config.EncryptedUrl : MaskUrl(config.EncryptedUrl),
            method = config.EncryptedMethod,
            headers = headersDict,
            bodyTemplate = config.BodyTemplate,
            isEnabled = config.IsEnabled,
            bucketEvents = config.BucketEvents,
            lastTriggeredAt = config.LastTriggeredAt,
            triggerCount = config.TriggerCount
        });
    }

    internal static async Task<IResult> SaveWebhookConfig(
        string bucket,
        [FromBody] WebhookConfigRequest request,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] Beacon.Security.OutboundNetwork network)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        if (await bucketRepository.IsArchivedAsync(bucket.Trim().ToLowerInvariant()))
        {
            return Results.Conflict(new { error = "Bucket is archived" });
        }

        if (string.IsNullOrWhiteSpace(request.Url))
        {
            return Results.BadRequest(new { error = "URL is required" });
        }

        if (string.IsNullOrWhiteSpace(request.Method))
        {
            return Results.BadRequest(new { error = "HTTP method is required" });
        }

        var validMethods = new[] { "GET", "POST", "PUT", "PATCH", "DELETE" };
        if (!validMethods.Contains(request.Method.ToUpperInvariant()))
        {
            return Results.BadRequest(new { error = "Invalid HTTP method" });
        }

        // Validate URL format
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            return Results.BadRequest(new { error = "Invalid URL format" });
        }

        // SSRF protection: same guard the delivery path uses, so the two cannot drift apart.
        if (await Beacon.Security.SsrfGuard.ResolveAndValidateAsync(request.Url, network.AllowPrivateNetwork) is null)
        {
            return Results.BadRequest(new { error = "URL must not point to a private or reserved address" });
        }

        var secret = await webhookService.SaveWebhookConfigAsync(
            bucket.Trim().ToLowerInvariant(),
            request.Url,
            request.Method,
            request.Headers,
            request.BodyTemplate,
            request.BucketEvents);

        return Results.Ok(new
        {
            success = true,
            signingSecret = secret
        });
    }

    internal static async Task<IResult> GetWebhooks(
        HttpContext context,
        [FromServices] IWebhookService webhookService)
    {
        var reveal = context.User.IsInRole("admin");
        var configs = await webhookService.GetWebhookConfigsAsync();
        return Results.Ok(configs.Select(c => new
        {
            bucket = c.Bucket,
            url = reveal ? c.EncryptedUrl : MaskUrl(c.EncryptedUrl),
            method = c.EncryptedMethod,
            isEnabled = c.IsEnabled,
            lastTriggeredAt = c.LastTriggeredAt,
            triggerCount = c.TriggerCount
        }));
    }

    internal sealed record WebhookEnabledRequest(bool Enabled);

    internal static async Task<IResult> SetWebhookEnabled(
        string bucket,
        [FromBody] WebhookEnabledRequest request,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        if (await bucketRepository.IsArchivedAsync(normalizedBucket))
        {
            return Results.Conflict(new { error = "Bucket is archived" });
        }

        return await webhookService.SetWebhookEnabledAsync(normalizedBucket, request.Enabled)
            ? Results.Ok(new { isEnabled = request.Enabled })
            : Results.NotFound(new { error = "Webhook is not configured" });
    }

    internal static async Task<string?> RequireUserSignInProblemAsync(BeaconDbContext db, string? userAuthentication)
    {
        if (userAuthentication is not ("user" or "both"))
            return "Password sign-in is off. Set USER_AUTHENTICATION to user or both first.";
        if (!await db.Users.AnyAsync(u => u.IsEnabled && u.Role == "admin"))
            return "Add an enabled admin user first, or no one can sign in to the admin panel.";
        return null;
    }

    private static async Task<IResult> RotateWebhookSecret(
        string bucket,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        if (await bucketRepository.IsArchivedAsync(normalizedBucket))
        {
            return Results.Conflict(new { error = "Bucket is archived" });
        }

        var secret = await webhookService.RotateWebhookSecretAsync(normalizedBucket);
        return secret is null
            ? Results.NotFound(new { error = "Webhook is not configured" })
            : Results.Ok(new { signingSecret = secret });
    }

    private static async Task<IResult> DeleteWebhookConfig(
        string bucket,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        if (await bucketRepository.IsArchivedAsync(bucket.Trim().ToLowerInvariant()))
        {
            return Results.Conflict(new { error = "Bucket is archived" });
        }

        await webhookService.DeleteWebhookConfigAsync(bucket.Trim().ToLowerInvariant());
        return Results.Ok(new { success = true });
    }

    private static async Task<IResult> GetWebhookErrors(
        string bucket,
        HttpContext context,
        [FromServices] IWebhookRepository webhookRepository)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        var errors = await webhookRepository.GetRecentErrorsAsync(bucket.Trim().ToLowerInvariant());
        return WebhookErrors(errors, context);
    }

    private static async Task<IResult> GetAllWebhookErrors(
        HttpContext context,
        [FromServices] IWebhookService webhookService,
        [FromServices] IWebhookRepository webhookRepository)
    {
        var errors = await webhookRepository.GetRecentErrorsAsync(await webhookService.GetWebhookBucketsAsync());
        return WebhookErrors(errors.OrderByDescending(e => e.OccurredAt), context);
    }

    private static IResult WebhookErrors(IEnumerable<WebhookDeliveryError> errors, HttpContext context)
    {
        var reveal = context.User.IsInRole("admin");
        return Results.Ok(errors.Select(e => new
        {
            id = e.Id,
            bucket = e.Bucket,
            errorMessage = e.ErrorMessage,
            statusCode = e.StatusCode,
            occurredAt = e.OccurredAt,
            requestUrl = reveal ? e.RequestUrl : MaskUrl(e.RequestUrl),
            requestMethod = e.RequestMethod,
            attemptCount = e.AttemptCount,
            stackTrace = e.StackTrace
        }));
    }

    private static async Task<IResult> DeleteWebhookError(
        string bucket,
        Guid id,
        [FromServices] IWebhookRepository webhookRepository)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        await webhookRepository.DeleteErrorAsync(id);
        return Results.Ok(new { success = true });
    }

    private static async Task<IResult> ClearWebhookErrors(
        string bucket,
        [FromServices] IWebhookRepository webhookRepository)
    {
        var bucketValidation = InputValidator.ValidateBucket(bucket);
        if (!bucketValidation.IsValid)
        {
            return Results.BadRequest(new { error = bucketValidation.Error });
        }

        await webhookRepository.ClearErrorsAsync(bucket.Trim().ToLowerInvariant());
        return Results.Ok(new { success = true });
    }

    private static async Task StreamEvents(
        HttpContext context,
        [FromServices] AdminNotificationService notifications,
        [FromServices] IHostApplicationLifetime lifetime)
    {
        if (!notifications.TryOpenStream())
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "60";
            await context.Response.WriteAsJsonAsync(ApiError.ForStatus(StatusCodes.Status503ServiceUnavailable));
            return;
        }

        context.Response.Headers.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.Connection = "keep-alive";

        // End on shutdown too; Kestrel otherwise waits the full shutdown timeout for open streams.
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var cancellationToken = stopping.Token;

        try
        {
            await context.Response.Body.FlushAsync(cancellationToken);
            await foreach (var notification in notifications.SubscribeAllAsync(cancellationToken))
            {
                string eventType;
                string json;

                switch (notification)
                {
                    case WebhookErrorNotification webhook:
                        eventType = "webhook-error";
                        json = JsonSerializer.Serialize(new
                        {
                            bucket = webhook.Bucket,
                            errorMessage = webhook.ErrorMessage,
                            statusCode = webhook.StatusCode,
                            occurredAt = webhook.OccurredAt
                        });
                        break;
                    case WorkflowUpdateNotification:
                        eventType = "workflow-update";
                        json = "{}";
                        break;
                    case ConsentUpdateNotification consentUpdate:
                        eventType = "consent-update";
                        json = JsonSerializer.Serialize(new
                        {
                            bucket = consentUpdate.Bucket
                        });
                        break;
                    default:
                        continue;
                }

                await context.Response.WriteAsync($"event: {eventType}\ndata: {json}\n\n", cancellationToken);
                await context.Response.Body.FlushAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return; // client disconnected or app stopping; expected for SSE
        }
        finally
        {
            notifications.CloseStream();
        }
    }

    private static async Task TriggerWebhookSafe(
        IWebhookService webhookService,
        IConsentRepository repository,
        ILogger logger,
        string bucket,
        string email,
        string emailHash,
        string? customFieldsJson)
    {
        try
        {
            var normalizedBucket = bucket.Trim().ToLowerInvariant();

            // Fetch full permission snapshot for this email
            var records = await repository.GetByEmailAsync(normalizedBucket, emailHash);
            var permissions = records.Select(r => new PermissionState
            {
                Permission = r.Permission,
                Status = r.Status
            }).ToList();

            if (permissions.Count == 0) return;

            var data = new WebhookTriggerData
            {
                Bucket = normalizedBucket,
                Email = email.Trim().ToLowerInvariant(),
                EmailHash = emailHash,
                Permissions = permissions,
                CustomFields = customFieldsJson
            };

            await webhookService.TriggerWebhookAsync(normalizedBucket, data);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Webhook trigger failed for bucket {Bucket}", bucket);
            logger.LogDebug(ex, "Webhook trigger failure detail");
        }
    }

    private static readonly HashSet<string> ValidIdentitySortFields =
        new(StringComparer.OrdinalIgnoreCase) { "id", "buckets", "lastchanged", "email", "name", "firstseen" };

    private static async Task<IResult> GetIdentities(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDir = null,
        [FromQuery] string? search = null,
        [FromQuery] string? searchType = null,
        [FromServices] IConsentRepository repository = null!,
        [FromServices] Encryptor encryptor = null!,
        CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 10;
        if (pageSize > 100) pageSize = 100;

        if (search != null && search.Length > 200)
            return Results.BadRequest(new { error = "Search query too long" });
        if (searchType != null && searchType is not ("any" or "id" or "email" or "name"))
            return Results.BadRequest(new { error = "Invalid searchType" });
        searchType = ResolveSearchType(searchType, search);
        if (sortDir != null && sortDir is not ("asc" or "desc"))
            return Results.BadRequest(new { error = "Invalid sortDir" });
        if (sortBy != null && !ValidIdentitySortFields.Contains(sortBy))
            return Results.BadRequest(new { error = "Invalid sortBy field" });

        PagedResult<IdentityInfo> result;
        var contactSearch = searchType is "any" or "email" or "name" && !string.IsNullOrWhiteSpace(search);
        var mappings = contactSearch || IsContactSort(sortBy) ? await repository.GetEmailHashMappingsAsync(MaxContactScan + 1, ct) : [];
        if (mappings.Count > MaxContactScan) return TooManyContacts();

        if (IsContactSort(sortBy))
        {
            // Encrypted columns: decrypt in parallel, sort in memory, then paginate.
            result = await GetIdentitiesSortedByContactAsync(
                page, pageSize, sortBy!, sortDir, search, searchType, mappings, repository, encryptor, ct);
        }
        else if (contactSearch)
        {
            var searchLower = search!.Trim().ToLowerInvariant();
            var matchingHashes = new System.Collections.Concurrent.ConcurrentBag<string>();
            await Parallel.ForEachAsync(mappings,
                new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
                (mapping, token) =>
                {
                    var email = searchType == "name" ? null : TryDecrypt(encryptor, mapping.EncryptedEmail);
                    var name = searchType == "email" ? null : TryDecrypt(encryptor, mapping.EncryptedName);
                    if (MatchesContact(searchType, email, name, mapping.EmailHash, searchLower))
                        matchingHashes.Add(mapping.EmailHash);
                    return ValueTask.CompletedTask;
                });
            result = await repository.GetIdentitiesByHashesAsync([.. matchingHashes], page, pageSize, sortBy, sortDir, ct);
        }
        else
        {
            result = await repository.GetIdentitiesAsync(page, pageSize, sortBy, sortDir, search, ct);
        }

        await DecryptIdentityEmailsAsync(result.Records, repository, encryptor, ct);

        return Results.Ok(new
        {
            records = result.Records.Select(r => new
            {
                emailHash = r.EmailHash,
                email = r.Email,
                name = r.Name,
                bucketCount = r.BucketCount,
                firstSeen = r.FirstSeen,
                lastChanged = r.LastChanged
            }),
            total = result.Total,
            page = result.Page,
            pageSize = result.PageSize
        });
    }

    private static async Task<PagedResult<IdentityInfo>> GetIdentitiesSortedByContactAsync(
        int page, int pageSize, string sortBy, string? sortDir, string? search, string? searchType,
        IReadOnlyList<(string EmailHash, string? EncryptedEmail, string? EncryptedName)> mappings,
        IConsentRepository repository, Encryptor encryptor, CancellationToken ct)
    {
        var decrypted = new System.Collections.Concurrent.ConcurrentBag<(string Hash, string? Email, string? Name)>();
        await Parallel.ForEachAsync(mappings,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
            (mapping, token) =>
            {
                decrypted.Add((mapping.EmailHash, TryDecrypt(encryptor, mapping.EncryptedEmail), TryDecrypt(encryptor, mapping.EncryptedName)));
                return ValueTask.CompletedTask;
            });

        IEnumerable<(string Hash, string? Email, string? Name)> filtered = decrypted;
        if (!string.IsNullOrWhiteSpace(search))
        {
            var searchLower = search.Trim().ToLowerInvariant();
            filtered = decrypted.Where(x => MatchesContact(searchType, x.Email, x.Name, x.Hash, searchLower));
        }

        Func<(string Hash, string? Email, string? Name), string> key = sortBy.Equals("name", StringComparison.OrdinalIgnoreCase)
            ? x => x.Name ?? string.Empty
            : x => x.Email ?? string.Empty;
        // Records without a value sort last in both directions.
        var withValueFirst = filtered.OrderBy(x => key(x).Length == 0);
        var sorted = (sortDir?.ToLowerInvariant() == "asc"
            ? withValueFirst.ThenBy(key, StringComparer.OrdinalIgnoreCase)
            : withValueFirst.ThenByDescending(key, StringComparer.OrdinalIgnoreCase))
            .ToList();

        var total = sorted.Count;
        var pageHashes = sorted.Skip((page - 1) * pageSize).Take(pageSize).Select(x => x.Hash).ToList();

        if (pageHashes.Count == 0)
            return new PagedResult<IdentityInfo> { Records = [], Total = total, Page = page, PageSize = pageSize };

        var pageResult = await repository.GetIdentitiesByHashesAsync(pageHashes, 1, pageHashes.Count, null, null, ct);

        var emailByHash = sorted
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToDictionary(x => x.Hash, x => x.Email);
        foreach (var record in pageResult.Records)
        {
            if (emailByHash.TryGetValue(record.EmailHash, out var email))
                record.Email = email;
        }

        // Re-order to match the email-sorted page order
        var ordered = pageHashes
            .Select(h => pageResult.Records.FirstOrDefault(r => r.EmailHash == h))
            .OfType<IdentityInfo>()
            .ToList();

        return new PagedResult<IdentityInfo> { Records = ordered, Total = total, Page = page, PageSize = pageSize };
    }

    private static string? TryDecrypt(Encryptor encryptor, string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        try { return encryptor.Decrypt(value); } catch { return null; }
    }

    private static async Task DecryptIdentityEmailsAsync(
        IReadOnlyList<IdentityInfo> records,
        IConsentRepository repository,
        Encryptor encryptor,
        CancellationToken ct)
    {
        if (records.Count == 0) return;
        var hashes = records.Select(r => r.EmailHash).ToList();
        var contacts = await repository.GetEncryptedEmailsForHashesAsync(hashes, ct);
        foreach (var record in records)
        {
            if (!contacts.TryGetValue(record.EmailHash, out var contact)) continue;
            if (contact.EncryptedEmail != null)
                try { record.Email = encryptor.Decrypt(contact.EncryptedEmail); } catch { }
            if (contact.EncryptedName != null)
                try { record.Name = encryptor.Decrypt(contact.EncryptedName); } catch { }
        }
    }

    internal static async Task<IResult> ExportIdentities(
        [FromBody] ExportIdentitiesRequest? request,
        [FromServices] IConsentRepository repository,
        [FromServices] Encryptor encryptor,
        HttpContext context,
        CancellationToken ct)
    {
        var format = (request?.Format ?? "csv").ToLowerInvariant();
        if (!ExportWriter.Formats.Contains(format))
            return Results.BadRequest(new { error = "Invalid format. Must be 'csv', 'json', 'xml', or 'yaml'" });

        IReadOnlyList<string>? scope = null;
        if (request?.Hashes is { Count: > 0 })
        {
            if (request.Hashes.Count > 10_000)
                return Results.BadRequest(new { error = "Too many hashes selected. Maximum is 10,000." });

            foreach (var h in request.Hashes)
            {
                var v = InputValidator.ValidateEmailHash(h);
                if (!v.IsValid) return Results.BadRequest(new { error = $"Invalid hash: {v.Error}" });
            }
            scope = [.. request.Hashes.Select(h => h.ToLowerInvariant()).Distinct()];
        }

        string? bucket = null;
        if (!string.IsNullOrWhiteSpace(request?.Bucket))
        {
            bucket = request.Bucket.Trim().ToLowerInvariant();
            var bucketVal = InputValidator.ValidateBucket(bucket);
            if (!bucketVal.IsValid) return Results.BadRequest(new { error = bucketVal.Error });

            // to-do: loads full bucket rows for hashes, add a hash-only repository query if export latency matters.
            var inBucket = (await repository.GetAllBucketRecordsAsync(bucket, ct)).Select(r => r.EmailHash);
            scope = scope is null
                ? [.. inBucket]
                : [.. scope.Intersect(inBucket)];
        }

        // to-do: whole export in memory, matches bucket export; stream rows if memory becomes the limit.
        var records = scope switch
        {
            null => (await repository.GetIdentitiesAsync(1, MaxExportIdentities + 1, "lastchanged", "desc", ct: ct)).Records.ToList(),
            { Count: 0 } => [],
            { Count: > MaxExportIdentities } => null,
            _ => (await repository.GetIdentitiesByHashesAsync(scope, 1, scope.Count, "lastchanged", "desc", ct)).Records.ToList()
        };

        if (records is null or { Count: > MaxExportIdentities })
            return Results.UnprocessableEntity(new ApiError(ApiErrorCode.TooManyRows, $"The export exceeds {MaxExportIdentities} subscribers. Export one bucket or a selection."));

        if (records.Count > 0)
        {
            var hashes = records.Select(r => r.EmailHash).ToList();
            var contacts = await repository.GetEncryptedEmailsForHashesAsync(hashes, ct);
            await Parallel.ForEachAsync(records,
                new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
                (record, token) =>
                {
                    if (contacts.TryGetValue(record.EmailHash, out var c))
                    {
                        if (c.EncryptedEmail != null) try { record.Email = encryptor.Decrypt(c.EncryptedEmail); } catch { }
                        if (c.EncryptedName != null) try { record.Name = encryptor.Decrypt(c.EncryptedName); } catch { }
                    }
                    return ValueTask.CompletedTask;
                });
        }

        if (request?.Full == true)
        {
            var contactsByHash = records.ToDictionary(r => r.EmailHash);
            var consent = await repository.GetByEmailHashesAsync([.. contactsByHash.Keys], ct);
            var parsed = consent.Where(c => bucket is null || c.Bucket == bucket).Select(c => (Record: c, Fields: string.IsNullOrEmpty(c.CustomFields) ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(c.CustomFields))).ToList();
            var fieldKeys = parsed.SelectMany(p => p.Fields?.Keys ?? (IEnumerable<string>)[]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var fullRows = parsed.Select(p => FullCopyRow(p.Record, contactsByHash[p.Record.EmailHash], p.Fields, fieldKeys)).ToList();
            return ExportWriter.Write(context, $"beacon-subscribers-full-{(bucket is null ? "" : bucket + "-")}{DateTime.UtcNow:yyyyMMdd}", format, "subscribers", "permission", fullRows);
        }

        var rows = records.Select(r => new ExportWriter.Row
        {
            { "beaconId", r.EmailHash },
            { "email", r.Email },
            { "name", r.Name },
            { "buckets", r.BucketCount },
            { "createdAt", ExportWriter.Timestamp(r.FirstSeen) },
            { "updatedAt", ExportWriter.Timestamp(r.LastChanged) }
        }).ToList();
        return ExportWriter.Write(context, $"beacon-subscribers-{(bucket is null ? "" : bucket + "-")}{DateTime.UtcNow:yyyyMMdd}", format, "subscribers", "subscriber", rows);
    }

    internal static async Task<IResult> DeleteIdentity(
        string emailHash,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] AdminNotificationService notifications,
        [FromServices] IWebhookService webhookService,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] Encryptor encryptor,
        ILogger<Program> logger)
    {
        var validation = InputValidator.ValidateEmailHash(emailHash);
        if (!validation.IsValid)
            return Results.BadRequest(new { error = validation.Error });

        var result = await EraseIdentityAsync(emailHash.ToLowerInvariant(), context.User.Identity?.Name,
            repository, notifications, webhookService, configService, encryptor, logger);
        return result is null
            ? Results.NotFound()
            : Results.Ok(new { bucketsDeleted = result.Value.Buckets, permissionsDeleted = result.Value.Permissions });
    }

    internal sealed record DeleteIdentitiesRequest(IReadOnlyList<string>? Hashes);

    internal static async Task<IResult> DeleteIdentities(
        [FromBody] DeleteIdentitiesRequest request,
        HttpContext context,
        [FromServices] IConsentRepository repository,
        [FromServices] AdminNotificationService notifications,
        [FromServices] IWebhookService webhookService,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] Encryptor encryptor,
        ILogger<Program> logger)
    {
        if (request.Hashes is not { Count: > 0 })
            return Results.BadRequest(new { error = "Select at least one subscriber" });
        if (request.Hashes.Count > 1000)
            return Results.BadRequest(new { error = "Too many subscribers selected. Maximum is 1,000." });
        foreach (var h in request.Hashes)
        {
            var v = InputValidator.ValidateEmailHash(h);
            if (!v.IsValid) return Results.BadRequest(new { error = $"Invalid hash: {v.Error}" });
        }

        var identities = 0;
        foreach (var hash in request.Hashes.Select(h => h.ToLowerInvariant()).Distinct())
        {
            if (await EraseIdentityAsync(hash, context.User.Identity?.Name,
                    repository, notifications, webhookService, configService, encryptor, logger) is not null)
                identities++;
        }
        return Results.Ok(new { identitiesDeleted = identities });
    }

    private static async Task<(int Buckets, int Permissions)?> EraseIdentityAsync(
        string hash,
        string? actorId,
        IConsentRepository repository,
        AdminNotificationService notifications,
        IWebhookService webhookService,
        ISystemConfigurationService configService,
        Encryptor encryptor,
        ILogger logger)
    {
        var details = await repository.GetIdentityDetailsAsync(hash);
        if (details is null)
            return null;

        var erased = new List<(string Bucket, IReadOnlyList<ConsentRecord> Records)>();
        var deleted = 0;
        using (await repository.BeginTransactionAsync())
        {
            foreach (var bucket in details.Subscriptions.Select(s => s.Bucket).Distinct())
            {
                erased.Add((bucket, await repository.GetByEmailAsync(bucket, hash)));
                deleted += await repository.DeleteRecordAsync(bucket, hash, actorId);
            }
            // Deleted records read as opted in: the suppression row keeps the erased email opted out.
            await repository.SetSuppressedAsync([hash], true, ConsentSource.Erasure, actorId);
            await repository.CommitTransactionAsync();
        }

        logger.LogInformation(
            "Identity deletion: id={EmailId}, buckets={Buckets}, timestamp={Timestamp}",
            hash[..Math.Min(12, hash.Length)],
            erased.Count,
            DateTime.UtcNow);

        var config = configService.Get();
        foreach (var (bucket, records) in erased)
        {
            await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(bucket));
            await SendErasureNoticeAsync(webhookService, config, encryptor, logger, bucket, hash, records);
        }

        return (erased.Count, deleted);
    }

    internal sealed record IdentityNameRequest(string? Name);

    internal static async Task<IResult> UpdateIdentityName(
        string emailHash,
        [FromBody] IdentityNameRequest request,
        [FromServices] IConsentRepository repository,
        [FromServices] Encryptor encryptor)
    {
        var validation = InputValidator.ValidateEmailHash(emailHash);
        if (!validation.IsValid)
            return Results.BadRequest(new { error = validation.Error });

        var name = request.Name?.Trim();
        if (name is { Length: > 250 })
            return Results.BadRequest(new { error = "Name must be 250 characters or fewer" });

        var updated = await repository.UpdateNameAsync(
            emailHash.ToLowerInvariant(),
            string.IsNullOrEmpty(name) ? null : encryptor.Encrypt(name));
        return updated == 0 ? Results.NotFound() : Results.Ok(new { recordsUpdated = updated });
    }

    private static async Task<IResult> GetIdentityDetails(
        string emailHash,
        [FromServices] IConsentRepository repository = null!,
        [FromServices] Encryptor encryptor = null!)
    {
        var validation = InputValidator.ValidateEmailHash(emailHash);
        if (!validation.IsValid)
            return Results.BadRequest(new { error = validation.Error });

        var details = await repository.GetIdentityDetailsAsync(emailHash.ToLowerInvariant());
        if (details == null)
            return Results.NotFound();

        string? email = null;
        if (!string.IsNullOrEmpty(details.EncryptedEmail))
        {
            try { email = encryptor.Decrypt(details.EncryptedEmail); }
            catch { }
        }

        string? name = null;
        if (!string.IsNullOrEmpty(details.EncryptedName))
        {
            try { name = encryptor.Decrypt(details.EncryptedName); }
            catch { }
        }

        return Results.Ok(new
        {
            details.EmailHash,
            Email = email,
            Name = name,
            Suppressed = (await repository.GetSuppressedAsync([details.EmailHash])).Count > 0,
            details.Subscriptions
        });
    }

    private static readonly string _assemblyVersion =
        typeof(AdminEndpoints).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion
            ?.Split('+')[0]
        ?? "unknown";

    internal static IResult GetSystemConfiguration(
        [FromServices] ISystemConfigurationService configService,
        [FromServices] Encryptor encryptor) => Results.Ok(Masked(configService.Get(), encryptor));

    private static SystemConfig Masked(SystemConfig source, Encryptor encryptor)
    {
        var config = JsonSerializer.Deserialize<SystemConfig>(JsonSerializer.Serialize(source))!;
        config.EmailResendApiKey = MaskSecret(encryptor.Decrypt(config.EmailResendApiKey));
        config.EmailSmtpPassword = MaskSecret(encryptor.Decrypt(config.EmailSmtpPassword));
        config.ObjectStorageAccessKey = MaskSecret(encryptor.Decrypt(config.ObjectStorageAccessKey));
        config.ObjectStorageSecretKey = MaskSecret(encryptor.Decrypt(config.ObjectStorageSecretKey));
        config.Version = _assemblyVersion;
        return config;
    }

    private static async Task<IResult> SaveSystemConfiguration(
        [FromBody] SystemConfig config,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] Encryptor encryptor,
        [FromServices] BeaconDbContext db,
        [FromServices] Microsoft.Extensions.Options.IOptionsMonitor<Beacon.Security.ApiKeyAuthOptions> apiKeyOptions)
    {
        if (config.RequireUserSignIn && !configService.Get().RequireUserSignIn
            && await RequireUserSignInProblemAsync(db, apiKeyOptions.Get(Beacon.Security.ApiKeyAuthExtensions.SchemeName).UserAuthentication) is { } signInProblem)
            return Results.BadRequest(new { error = signInProblem });

        if (config.LoginFooter != null && config.LoginFooter.Length > 500)
            return Results.BadRequest(new { error = "Login footer must be 500 characters or less." });
        if (config.PromoBar != null && config.PromoBar.Length > 500)
            return Results.BadRequest(new { error = "Announcement bar must be 500 characters or less." });
        var existing = configService.Get();

        if (!Cronos.CronExpression.TryParse(config.OptimizationCron, out _))
            return Results.BadRequest(new { error = "Optimization schedule is not a valid cron expression. Use five fields, e.g. 0 3 * * 0." });

        if (config.EmailErrorLimit is < 0 or > 1000)
            return Results.BadRequest(new { error = "Error limit must be a number from 0 to 1000." });

        if (ValidateObjectStorage(config, existing) is { } storageError)
            return Results.BadRequest(new { error = storageError });

        HandleSecret(config, existing, encryptor,
            c => c.EmailResendApiKey, (c, v) => c.EmailResendApiKey = v);
        HandleSecret(config, existing, encryptor,
            c => c.EmailSmtpPassword, (c, v) => c.EmailSmtpPassword = v);
        HandleSecret(config, existing, encryptor,
            c => c.ObjectStorageAccessKey, (c, v) => c.ObjectStorageAccessKey = v);
        HandleSecret(config, existing, encryptor,
            c => c.ObjectStorageSecretKey, (c, v) => c.ObjectStorageSecretKey = v);

        await configService.SaveAsync(config);

        return Results.Ok(Masked(configService.Get(), encryptor));
    }

    private static async Task<IResult> GetEmailQueueStatus(
        [FromServices] EmailQueueRepository queue,
        [FromServices] ISystemConfigurationService configService,
        CancellationToken ct)
    {
        var state = await queue.GetStateAsync(ct);
        var paused = state.PausedAt is not null && configService.Get().EmailErrorLimit > 0;
        return Results.Ok(new
        {
            paused,
            pausedAt = paused ? state.PausedAt : null,
            lastError = paused ? state.LastError : null,
            waiting = paused ? await queue.CountPendingAsync(ct) : 0
        });
    }

    private static async Task<IResult> ResumeEmailQueue(
        HttpContext context,
        [FromServices] EmailQueueRepository queue,
        [FromServices] EmailDispatchTrigger trigger,
        [FromServices] ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        if (await queue.ResumeAsync(ct))
        {
            loggerFactory.CreateLogger(nameof(AdminEndpoints)).LogInformation("Email queue: sending resumed by {Actor}", context.User.Identity?.Name);
            trigger.SignalNow();
        }
        return Results.NoContent();
    }

    internal static string? ValidateObjectStorage(SystemConfig c, SystemConfig? existing = null)
    {
        if (!c.ObjectStorage) return null;
        if (existing is not null
            && c.ObjectStorage == existing.ObjectStorage
            && c.ObjectStorageProvider == existing.ObjectStorageProvider
            && c.ObjectStoragePublicUrl == existing.ObjectStoragePublicUrl)
            return null;
        if (c.ObjectStorageProvider is not ("s3" or "r2" or "minio"))
            return "Object storage requires a provider. Select S3, R2 or MinIO.";
        if (!Uri.TryCreate(c.ObjectStoragePublicUrl, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http"))
            return "Object storage requires a public URL. Enter the http(s) base URL of the bucket or CDN.";
        return null;
    }

    private static void HandleSecret(
        SystemConfig incoming,
        SystemConfig existing,
        Encryptor encryptor,
        Func<SystemConfig, string> getter,
        Action<SystemConfig, string> setter)
    {
        var existingMask = MaskSecret(encryptor.Decrypt(getter(existing)));
        var submitted = getter(incoming);
        if (submitted == existingMask)
            setter(incoming, getter(existing));
        else if (!string.IsNullOrEmpty(submitted))
            setter(incoming, encryptor.Encrypt(submitted));
    }

    private static async Task<IResult> TestObjectStorageConnection(
        [FromBody] ObjectStorageTestRequest request,
        [FromServices] Beacon.Security.OutboundNetwork network,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] Encryptor encryptor,
        CancellationToken ct)
    {
        static IResult Fail(string message) => Results.Ok(new { success = false, message, latencyMs = 0 });

        // The form contains the masked saved keys: test with the stored keys.
        var saved = configService.Get();
        request = request with
        {
            AccessKey = Unmask(request.AccessKey, saved.ObjectStorageAccessKey, encryptor),
            SecretKey = Unmask(request.SecretKey, saved.ObjectStorageSecretKey, encryptor)
        };
        if (ObjectStorageTestProblem(request) is { } problem)
            return Fail(problem);

        // A custom endpoint is an arbitrary URL; without this the probe is an internal port scanner
        // whose results are read back through the error message.
        if (!network.AllowPrivateNetwork && !string.IsNullOrWhiteSpace(request.Endpoint) &&
            await Beacon.Security.SsrfGuard.ResolveAndValidateAsync(request.Endpoint, ct: ct) is null)
        {
            return Fail("Endpoint must be an http(s) URL that resolves to a public address. Set ALLOW_PRIVATE_NETWORK=true to allow storage on your own network.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ObjectStorageTestTimeout);
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var client = BuildTestS3Client(request, network.AllowPrivateNetwork);
            await client.GetBucketLocationAsync(request.Bucket!.Trim(), timeout.Token);
            sw.Stop();

            return Results.Ok(new
            {
                success = true,
                message = "Connection successful.",
                latencyMs = (int)sw.ElapsedMilliseconds
            });
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail($"Endpoint did not respond within {ObjectStorageTestTimeout.TotalSeconds:0} seconds. Check the endpoint URL and region.");
        }
        catch (Exception ex) when (DescribeObjectStorageError(ex) is { } message)
        {
            return Fail(message);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Object storage connection test failed");
            return Fail("Connection failed. See server logs.");
        }
    }

    private static readonly TimeSpan ObjectStorageTestTimeout = TimeSpan.FromSeconds(10);

    internal static string? Unmask(string? submitted, string stored, Encryptor encryptor)
    {
        if (string.IsNullOrEmpty(submitted)) return submitted;
        var plain = encryptor.Decrypt(stored);
        return submitted == MaskSecret(plain) ? plain : submitted;
    }

    /// <summary>Names the fields the connection test needs and the request lacks, or null.</summary>
    internal static string? ObjectStorageTestProblem(ObjectStorageTestRequest request)
    {
        if (request.Provider is not ("s3" or "r2" or "minio"))
            return "Select a provider: AWS S3, Cloudflare R2 or MinIO.";
        string[] missing =
        [
            .. request.Provider is not "s3" && string.IsNullOrWhiteSpace(request.Endpoint) ? ["endpoint URL"] : Array.Empty<string>(),
            .. string.IsNullOrWhiteSpace(request.Bucket) ? ["bucket name"] : Array.Empty<string>(),
            .. string.IsNullOrWhiteSpace(request.AccessKey) ? ["access key ID"] : Array.Empty<string>(),
            .. string.IsNullOrWhiteSpace(request.SecretKey) ? ["secret access key"] : Array.Empty<string>(),
        ];
        return missing switch
        {
            [] => null,
            [var one] => $"Enter the {one}.",
            _ => $"Enter the {string.Join(", ", missing[..^1])} and {missing[^1]}."
        };
    }

    /// <summary>Plain message for a known storage failure, or null.</summary>
    internal static string? DescribeObjectStorageError(Exception ex) => ex switch
    {
        Amazon.S3.AmazonS3Exception { ErrorCode: "NoSuchBucket" } => "Bucket not found. Check the bucket name.",
        Amazon.S3.AmazonS3Exception { ErrorCode: "InvalidAccessKeyId" } => "Access key ID not recognised. Check the access key ID.",
        Amazon.S3.AmazonS3Exception { ErrorCode: "SignatureDoesNotMatch" } => "Secret access key does not match the access key ID.",
        Amazon.S3.AmazonS3Exception { ErrorCode: "AccessDenied" } => "Access denied. Give the key read access to this bucket.",
        Amazon.S3.AmazonS3Exception { ErrorCode: "AuthorizationHeaderMalformed" or "PermanentRedirect" or "IllegalLocationConstraintException" }
            => "Region does not match the bucket. Check the region.",
        Amazon.S3.AmazonS3Exception s3 => $"Storage returned {s3.ErrorCode ?? ((int)s3.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)}.",
        UriFormatException => "Endpoint URL is not valid. Enter an http(s) URL.",
        HttpRequestException or { InnerException: HttpRequestException } => "Endpoint unreachable. Check the endpoint URL.",
        _ => null
    };

    private static Amazon.S3.AmazonS3Client BuildTestS3Client(ObjectStorageTestRequest req, bool allowPrivateNetwork) =>
        S3ObjectStorageService.CreateClient(
            req.Provider, req.Endpoint, req.Region, req.AccessKey, req.SecretKey, allowPrivateNetwork);

    private static async Task<IResult> FlushCache(
        [FromServices] IBeaconCacheService cache,
        CancellationToken ct)
    {
        await cache.FlushAsync(ct);
        return Results.NoContent();
    }

    private static IResult GetCacheStats(
        [FromServices] IBeaconCacheService cache,
        [FromServices] ISystemConfigurationService configService)
    {
        var cfg = configService.Get();
        return Results.Ok(new
        {
            enabled = cfg.EnableCaching,
            provider = cfg.EnableCaching ? "memory" : "none",
            approximateKeyCount = cache.KeyCount
        });
    }

    private static IResult GetDatabaseOptimization([FromServices] DatabaseOptimizer optimizer) =>
        Results.Ok(new { supported = optimizer.IsSupported(), running = optimizer.IsRunning, lastRun = optimizer.LastRun });

    private static async Task<IResult> RunDatabaseOptimization(
        [FromServices] DatabaseOptimizer optimizer,
        [FromServices] ISystemConfigurationService configService)
    {
        if (!optimizer.IsSupported())
            return Results.BadRequest(new { error = "Optimization requires SQLite. Other databases maintain storage and statistics themselves." });
        // The run outlives a closed admin tab: VACUUM is not interrupted halfway.
        var run = await optimizer.RunAsync(configService.Get().OptimizationVacuum, CancellationToken.None);
        return run is null
            ? Results.Conflict(new { error = "Optimization is already running. Try again when it finishes." })
            : Results.Ok(run);
    }

    // Drops userinfo and query, which can carry credentials.
    internal static string? MaskUrl(string? url)
    {
        if (string.IsNullOrEmpty(url)) return url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "********";

        var masked = new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.ToString();
        return uri.Query.Length > 0 ? masked + "?********" : masked;
    }

    private static string MaskSecret(string? decryptedValue)
    {
        if (string.IsNullOrEmpty(decryptedValue)) return string.Empty;

        // Resend keys: re_12345678... (show prefix + 8 chars)
        if (decryptedValue.StartsWith("re_", StringComparison.OrdinalIgnoreCase) && decryptedValue.Length > 12)
        {
            return decryptedValue[..11] + "...";
        }

        // Generic secrets: first 4 chars + stars + last 4 chars if long enough
        if (decryptedValue.Length > 12)
        {
            return decryptedValue[..4] + "********" + decryptedValue[^4..];
        }

        return "********";
    }

    private static async Task<IResult> GetBucketOptions(
        string bucket,
        [FromServices] BucketOptionsRepository repo,
        [FromServices] BucketRepository buckets,
        [FromServices] ISystemConfigurationService config,
        [FromServices] SurveyRepository surveys,
        CancellationToken ct)
    {
        var normalized = bucket.Trim().ToLowerInvariant();
        var options = await repo.GetAsync(normalized);
        var reasons = SurveyReason.Read(options.SurveyConfig);
        var counts = await surveys.CountByReasonAsync(normalized, ct);
        return Results.Ok(new
        {
            options.Bucket,
            options.DoubleOptIn,
            options.UtmCampaign,
            options.UpdatedAt,
            surveyReasons = reasons.Select(reason => new { reason.Id, reason.Label, responses = counts.GetValueOrDefault(reason.Id) }),
            surveyOffered = await surveys.CountOfferedAsync(normalized, ct),
            surveyAnswered = counts.Values.Sum(),
            surveyBlocker = SurveyReason.Blocker(config.Get().EnableUnsubscribeSurveys, reasons.Length,
                await buckets.IsArchivedAsync(normalized))
        });
    }

    private static async Task<IResult> SaveBucketOptions(
        string bucket,
        [FromBody] BucketOptionsRequest request,
        [FromServices] BucketOptionsRepository repo)
    {
        var validation = InputValidator.ValidateBucket(bucket);
        if (!validation.IsValid)
            return Results.BadRequest(new { error = validation.Error });

        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        var survey = (await repo.GetAsync(normalizedBucket)).SurveyConfig;
        if (request.SurveyReasons is { } reasons
            && !SurveyReason.TryConfigure(reasons, SurveyReason.Read(survey), out survey))
            return Results.BadRequest(new { error = $"Use up to {SurveyReason.MaxReasons} distinct reasons of 1 to {SurveyReason.MaxLabelLength} characters." });

        await repo.SaveAsync(new BucketOptions
        {
            Bucket = normalizedBucket,
            DoubleOptIn = request.DoubleOptIn,
            UtmCampaign = string.IsNullOrWhiteSpace(request.UtmCampaign) ? null : request.UtmCampaign.Trim(),
            SurveyConfig = survey,
            UpdatedAt = DateTime.UtcNow
        });
        return Results.Ok();
    }

    /// <param name="SurveyReasons">If null: the stored reasons are kept.</param>
    private sealed record BucketOptionsRequest(bool DoubleOptIn, string? UtmCampaign = null,
        SurveyReasonInput?[]? SurveyReasons = null);

    // Empty when UTM tracking is off: the preference page does not record the parameters.
    internal static string UtmQuery(bool enabled, string? campaign, string? source, string? medium)
    {
        if (!enabled) return string.Empty;
        var parts = new[] { ("utm_campaign", campaign), ("utm_source", source), ("utm_medium", medium) }
            .Where(p => !string.IsNullOrWhiteSpace(p.Item2))
            .Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2!)}")
            .ToArray();
        return parts.Length > 0 ? "?" + string.Join("&", parts) : string.Empty;
    }

    private static async Task<IResult> ExportBucketTokens(
        string bucket,
        [FromBody] ExportBucketTokensRequest request,
        [FromServices] IConsentRepository repository,
        [FromServices] TokenGenerator generator,
        [FromServices] TokenValidator validator,
        [FromServices] Encryptor encryptor,
        [FromServices] Beacon.Core.Services.InstanceOptions instanceOptions,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] HostRoutingOptions routingOptions,
        HttpContext context,
        CancellationToken ct)
    {
        if (request.ExpiryDays > MaxExpiryDays)
            return ApiError.BadRequest(ApiErrorCode.InvalidExpiry, $"expiryDays must be between 1 and {MaxExpiryDays}.");

        var normalized = bucket.Trim().ToLowerInvariant();
        var records = await repository.GetAllBucketRecordsAsync(normalized, ct);

        var baseUrl = !string.IsNullOrEmpty(instanceOptions.PublicUrl)
            ? instanceOptions.PublicUrl.TrimEnd('/')
            : $"{context.Request.Scheme}://{context.Request.Host.Host}:{routingOptions.ApiPort}";

        var qs = UtmQuery(configService.Get().EnableUtmTracking, request.UtmCampaign, request.UtmSource, request.UtmMedium);

        var tokenOptions = new Tokens.GenerateTokenRequest
        {
            AllowReplay = true,
            ExpiryDays = request.ExpiryDays > 0 ? request.ExpiryDays : 30,
            Language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language
        };

        var format = (request.Format ?? "csv").ToLowerInvariant();
        if (!ExportWriter.Formats.Contains(format))
            return Results.BadRequest(new { error = "Invalid format. Must be 'csv', 'json', 'xml', or 'yaml'" });

        var rows = new List<ExportWriter.Row>(records.Count);

        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.EncryptedEmail)) continue;

            string email;
            try { email = encryptor.Decrypt(record.EncryptedEmail); }
            catch { continue; }
            if (string.IsNullOrWhiteSpace(email)) continue;

            string[] permissionNames;
            if (!string.IsNullOrEmpty(request.Permission))
            {
                if (!record.Permissions.ContainsKey(request.Permission)) continue;
                permissionNames = [request.Permission];
            }
            else
            {
                permissionNames = [.. record.Permissions.Keys];
            }

            if (permissionNames.Length == 0) continue;

            var token = generator.Generate(normalized, email, permissionNames, tokenOptions, context.User.Identity?.Name);
            rows.Add(new ExportWriter.Row
            {
                { "beaconId", record.EmailHash },
                { "email", email },
                { "name", TryDecrypt(encryptor, record.EncryptedName) },
                { "tracking", TrackingGroup(normalized, $"{baseUrl}/u/{token}{qs}", validator.Validate(token).Payload?.ExpiresAtUtc) }
            });
        }

        return ExportWriter.Write(context, $"beacon-links-{normalized}-{DateTime.UtcNow:yyyyMMdd}", format, "links", "link", rows);
    }

    private static ExportWriter.Row TrackingGroup(string bucket, string? url, DateTime? expiresAt) => new()
    {
        { "campaign", bucket },
        { "url", url },
        { "expiresAt", expiresAt is { } e ? ExportWriter.Timestamp(e) : null }
    };

    internal static string CsvEscape(string value)
    {
        // Spreadsheets evaluate cells starting with these as formulas.
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;

        return value.AsSpan().IndexOfAny(",\"\n\r") >= 0
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;
    }

    private static bool MatchesWildcard(string? text, string pattern)
    {
        if (text is null) return false;
        if (!pattern.Contains('*'))
            return text.Contains(pattern, StringComparison.OrdinalIgnoreCase);
        var regexPattern = "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$";
        return Regex.IsMatch(text, regexPattern, RegexOptions.IgnoreCase);
    }

    internal sealed record ExportIdentitiesRequest(
        IReadOnlyList<string>? Hashes = null,
        string Format = "csv",
        bool Full = false,
        string? Bucket = null);

    internal static ExportWriter.Row FullCopyRow(ConsentRecord record, IdentityInfo contact, IReadOnlyDictionary<string, string>? fields, IReadOnlyList<string> fieldKeys)
    {
        var row = new ExportWriter.Row
        {
            { "beaconId", record.EmailHash },
            { "email", contact.Email },
            { "name", contact.Name },
            { "bucket", record.Bucket },
            { "permission", record.Permission },
            { "status", JsonNamingPolicy.CamelCase.ConvertName(record.Status.ToString()) },
            { "source", JsonNamingPolicy.CamelCase.ConvertName(record.Source.ToString()) },
            { "consentText", record.ConsentText },
            { "changedAt", ExportWriter.Timestamp(record.ChangedAt) }
        };
        if (fieldKeys.Count > 0)
        {
            var group = new ExportWriter.Row();
            foreach (var key in fieldKeys) group.Add(key, fields?.GetValueOrDefault(key));
            row.Add("customFields", group);
        }
        return row;
    }

    internal sealed record ExportBucketRecordsRequest(
        IReadOnlyList<string>? Hashes = null,
        string Format = "csv",
        bool IncludeTracking = false,
        string? Permission = null,
        string? UtmCampaign = null,
        string? UtmSource = null,
        string? UtmMedium = null,
        int ExpiryDays = 30,
        string Language = "en");

    private static async Task<IResult> ExportBucketRecords(
        string bucket,
        [FromBody] ExportBucketRecordsRequest? request,
        [FromServices] IConsentRepository repository,
        [FromServices] Encryptor encryptor,
        [FromServices] TokenGenerator generator,
        [FromServices] TokenValidator validator,
        [FromServices] Beacon.Core.Services.InstanceOptions instanceOptions,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] HostRoutingOptions routingOptions,
        [FromServices] IAuthorizationService authorization,
        HttpContext context,
        CancellationToken ct)
    {
        var normalized = bucket.Trim().ToLowerInvariant();
        var bucketVal = InputValidator.ValidateBucket(normalized);
        if (!bucketVal.IsValid) return Results.BadRequest(new { error = bucketVal.Error });

        var format = (request?.Format ?? "csv").ToLowerInvariant();
        if (!ExportWriter.Formats.Contains(format))
            return Results.BadRequest(new { error = "Invalid format. Must be 'csv', 'json', 'xml', or 'yaml'" });

        // Tracking links are replayable preference tokens: minting them is a consent write.
        if (request?.IncludeTracking == true && !(await authorization.AuthorizeAsync(context.User, "TokensWrite")).Succeeded)
            return Results.Forbid();

        if (request?.ExpiryDays > MaxExpiryDays)
            return ApiError.BadRequest(ApiErrorCode.InvalidExpiry, $"expiryDays must be between 1 and {MaxExpiryDays}.");

        if (request?.Hashes is { Count: > 10_000 })
            return Results.BadRequest(new { error = "Too many hashes selected. Maximum is 10,000." });

        if (request?.Hashes != null)
            foreach (var h in request.Hashes)
            {
                var v = InputValidator.ValidateEmailHash(h);
                if (!v.IsValid) return Results.BadRequest(new { error = $"Invalid hash: {v.Error}" });
            }

        var allRecords = await repository.GetAllBucketRecordsAsync(normalized, ct);

        IEnumerable<EmailPermissions> filtered = request?.Hashes is { Count: > 0 }
            ? allRecords.Where(r => request.Hashes.Contains(r.EmailHash))
            : allRecords;

        var records = filtered.ToList();
        var permissions = records
            .SelectMany(r => r.Permissions.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p)
            .ToList();

        var customFieldKeys = records
            .SelectMany(r => r.CustomFields?.Keys ?? (IEnumerable<string>)[])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k)
            .ToList();

        await Parallel.ForEachAsync(records,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
            (record, _) =>
            {
                if (!string.IsNullOrEmpty(record.EncryptedEmail))
                    try { record.Email = encryptor.Decrypt(record.EncryptedEmail); } catch { }
                if (!string.IsNullOrEmpty(record.EncryptedName))
                    try { record.Name = encryptor.Decrypt(record.EncryptedName); } catch { }
                return ValueTask.CompletedTask;
            });

        Dictionary<string, (string Url, DateTime? ExpiresAt)>? trackingByHash = null;
        if (request?.IncludeTracking == true)
        {
            var baseUrl = !string.IsNullOrEmpty(instanceOptions.PublicUrl)
                ? instanceOptions.PublicUrl.TrimEnd('/')
                : $"{context.Request.Scheme}://{context.Request.Host.Host}:{routingOptions.ApiPort}";

            var qs = UtmQuery(configService.Get().EnableUtmTracking, request.UtmCampaign, request.UtmSource, request.UtmMedium);

            var tokenOpts = new Tokens.GenerateTokenRequest
            {
                AllowReplay = true,
                ExpiryDays = request.ExpiryDays > 0 ? request.ExpiryDays : 30,
                Language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language
            };

            trackingByHash = new Dictionary<string, (string, DateTime?)>(records.Count);
            foreach (var rec in records)
            {
                if (string.IsNullOrEmpty(rec.Email)) continue;
                string[] permNames;
                if (!string.IsNullOrEmpty(request.Permission))
                {
                    if (!rec.Permissions.ContainsKey(request.Permission)) continue;
                    permNames = [request.Permission];
                }
                else
                {
                    permNames = [.. rec.Permissions.Keys];
                }
                if (permNames.Length == 0) continue;
                var tok = generator.Generate(normalized, rec.Email, permNames, tokenOpts, context.User.Identity?.Name);
                trackingByHash[rec.EmailHash] = ($"{baseUrl}/u/{tok}{qs}", validator.Validate(tok).Payload?.ExpiresAtUtc);
            }
        }

        var rows = records.Select(r =>
        {
            var row = new ExportWriter.Row
            {
                { "beaconId", r.EmailHash },
                { "email", r.Email },
                { "name", r.Name }
            };
            var consent = new ExportWriter.Row();
            foreach (var p in permissions)
                consent.Add(p, r.Permissions.TryGetValue(p, out var v) && v);
            row.Add("consent", consent);
            if (customFieldKeys.Count > 0)
            {
                var fields = new ExportWriter.Row();
                foreach (var k in customFieldKeys)
                    fields.Add(k, r.CustomFields?.TryGetValue(k, out var v) == true ? v : null);
                row.Add("customFields", fields);
            }
            row.Add("createdAt", ExportWriter.Timestamp(r.FirstSeen));
            row.Add("updatedAt", ExportWriter.Timestamp(r.LastChanged));
            if (trackingByHash != null)
                row.Add("tracking", trackingByHash.TryGetValue(r.EmailHash, out var t) ? TrackingGroup(normalized, t.Url, t.ExpiresAt) : TrackingGroup(normalized, null, null));
            return row;
        }).ToList();

        return ExportWriter.Write(context, $"beacon-records-{normalized}-{DateTime.UtcNow:yyyyMMdd}", format, "records", "record", rows);
    }

    internal sealed record ExportBucketTokensRequest(
        string? Permission = null,
        string? UtmCampaign = null,
        string? UtmSource = null,
        string? UtmMedium = null,
        int ExpiryDays = 30,
        string? Language = null,
        string Format = "csv"); // "csv" | "json" | "xml"

    internal static async Task<IResult> GetWorkflowTasks(
        [FromQuery] int limit,
        [FromServices] WorkflowTaskRepository taskRepo,
        [FromServices] DataPolicyService dataPolicySvc,
        CancellationToken ct)
    {
        var effectiveLimit = limit > 0 ? Math.Min(limit, 200) : 50;
        var tasks = await taskRepo.GetRecentAsync(effectiveLimit, ct);
        var result = new List<object>(tasks.Count);
        foreach (var t in tasks)
        {
            // Live count of records an approval affects. At most one pending task exists per task type.
            int? pendingRecords = t is { Status: WorkflowTaskStatus.PendingApproval, PolicyDays: int days }
                ? await dataPolicySvc.CountAsync(t.TaskType, t.ScheduledAt, days, ct)
                : null;
            result.Add(new
            {
                t.Id,
                t.Reference,
                t.TaskType,
                t.Status,
                t.TriggeredBy,
                t.ScheduledAt,
                t.PolicyDays,
                t.StartedAt,
                t.CompletedAt,
                t.RecordsAffected,
                t.Notes,
                t.ErrorMessage,
                PendingRecords = pendingRecords
            });
        }
        return Results.Ok(result);
    }

    private static IResult TriggerDataPolicies(
        [FromServices] DataPolicyTrigger trigger)
    {
        trigger.Signal();
        return Results.Accepted();
    }

    private const int WorkflowRecordPreviewLimit = 200;

    /// <summary>Records a pending task affects on approval: the first 200, oldest first, plus the total.</summary>
    internal static async Task<IResult> GetWorkflowTaskRecords(
        Guid id,
        [FromServices] WorkflowTaskRepository taskRepo,
        [FromServices] DataPolicyService dataPolicySvc,
        [FromServices] Encryptor encryptor,
        CancellationToken ct)
    {
        var task = await taskRepo.GetByIdAsync(id, ct);
        if (task is null) return Results.NotFound();
        if (task is not { Status: WorkflowTaskStatus.PendingApproval, PolicyDays: int days })
            return Results.BadRequest(new { error = "Task is not pending approval." });

        var total = await dataPolicySvc.CountAsync(task.TaskType, task.ScheduledAt, days, ct);
        var records = await dataPolicySvc.ListAsync(task.TaskType, task.ScheduledAt, days, WorkflowRecordPreviewLimit, ct);
        return Results.Ok(new
        {
            Total = total,
            Records = records.Select(r => new
            {
                r.EmailHash,
                Email = TryDecrypt(encryptor, r.EncryptedEmail),
                r.Bucket,
                r.Permission,
                r.Status,
                r.ChangedAt
            })
        });
    }

    private static async Task<IResult> ApproveWorkflowTask(
        Guid id,
        [FromServices] DataPolicyService dataPolicySvc,
        [FromServices] AdminNotificationService notifications,
        CancellationToken ct)
    {
        var result = await dataPolicySvc.ApproveTaskAsync(id, ct);
        if (result.Outcome == TaskOperationOutcome.Success) await notifications.PublishWorkflowUpdateAsync();
        return result.Outcome switch
        {
            TaskOperationOutcome.NotFound => Results.NotFound(),
            TaskOperationOutcome.InvalidStatus => Results.BadRequest("Task is not pending approval."),
            _ => Results.Ok(result.Task)
        };
    }

    private static async Task<IResult> RejectWorkflowTask(
        Guid id,
        [FromServices] DataPolicyService dataPolicySvc,
        [FromServices] AdminNotificationService notifications,
        CancellationToken ct)
    {
        var result = await dataPolicySvc.RejectTaskAsync(id, ct);
        if (result.Outcome == TaskOperationOutcome.Success) await notifications.PublishWorkflowUpdateAsync();
        return result.Outcome switch
        {
            TaskOperationOutcome.NotFound => Results.NotFound(),
            TaskOperationOutcome.InvalidStatus => Results.BadRequest("Task is not pending approval."),
            _ => Results.Ok(result.Task)
        };
    }

    private static readonly Regex PartialHashPattern = new(@"^[a-fA-F0-9]{1,64}$", RegexOptions.Compiled);

    private static async Task<IResult> GetAuditLog(
        [FromQuery] string? bucket,
        [FromQuery] string? emailHash,
        [FromQuery] string? emailSearch,
        [FromQuery] string? search,
        [FromQuery] string? actor,
        [FromQuery] string? type,
        [FromQuery] int page = 1,
        [FromQuery] int size = 25,
        [FromServices] IConsentRepository repository = null!,
        [FromServices] Encryptor encryptor = null!,
        [FromServices] SurveyRepository surveyRepository = null!,
        CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        size = Math.Clamp(size, 1, 100);

        if (!string.IsNullOrWhiteSpace(emailHash) && !PartialHashPattern.IsMatch(emailHash.Trim()))
            return Results.BadRequest(new { error = "Invalid emailHash format" });
        if (search is { Length: > 200 })
            return Results.BadRequest(new { error = "Search query too long" });
        if (actor is { Length: > 100 })
            return Results.BadRequest(new { error = "Invalid actor" });
        AuditKind? kind = null;
        if (!string.IsNullOrWhiteSpace(type))
        {
            if (!Enum.TryParse<AuditKind>(type.Trim(), ignoreCase: true, out var parsed) || !Enum.IsDefined(parsed) || int.TryParse(type, out _))
                return Results.BadRequest(new { error = $"Invalid type. Use {string.Join(" or ", Enum.GetNames<AuditKind>())}." });
            kind = parsed;
        }
        if (!string.IsNullOrWhiteSpace(bucket))
        {
            var bucketVal = InputValidator.ValidateBucket(bucket.Trim());
            if (!bucketVal.IsValid) return Results.BadRequest(new { error = bucketVal.Error });
        }

        var normalizedBucket = string.IsNullOrWhiteSpace(bucket) ? null : bucket.Trim().ToLowerInvariant();
        string? normalizedHash = null;

        IReadOnlyList<string>? matchedHashes = null;
        if (ResolveSearchType("any", search) == "id")
            (emailHash, search) = (search, null);
        var (contactSearch, contactType) = string.IsNullOrWhiteSpace(search) ? (emailSearch, "email") : (search, "any");
        if (!string.IsNullOrWhiteSpace(contactSearch))
        {
            // Resolve email pattern to matching hashes (supports * wildcards)
            var searchLower = contactSearch.Trim().ToLowerInvariant();
            var mappings = await repository.GetEmailHashMappingsAsync(MaxContactScan + 1, ct);
            if (mappings.Count > MaxContactScan) return TooManyContacts();
            var found = new List<string>();
            foreach (var m in mappings)
            {
                var name = contactType == "email" ? null : TryDecrypt(encryptor, m.EncryptedName);
                if (MatchesContact(contactType, TryDecrypt(encryptor, m.EncryptedEmail), name, m.EmailHash, searchLower))
                    found.Add(m.EmailHash);
            }
            if (found.Count == 0 && contactType == "email")
                return Results.Ok(new { records = Array.Empty<object>(), total = 0, page, pageSize = size });
            matchedHashes = found;
        }
        else
        {
            normalizedHash = string.IsNullOrWhiteSpace(emailHash) ? null : emailHash.Trim().ToLowerInvariant();
        }

        var result = await repository.GetAuditAsync(normalizedBucket, normalizedHash, page, size, ct, matchedHashes, string.IsNullOrWhiteSpace(actor) ? null : actor.Trim(), kind, search);
        var auditIds = result.Records.Select(e => e.ParentId ?? e.Id).Distinct().ToList();
        var surveys = await surveyRepository.GetForAuditAsync(auditIds, ct);

        // Decrypt emails for audit records
        var distinctHashes = result.Records.Select(e => e.EmailHash).Distinct().ToList();
        var contactMap = distinctHashes.Count > 0
            ? await repository.GetEncryptedEmailsForHashesAsync(distinctHashes, ct)
            : new Dictionary<string, EncryptedContact>();

        string? DecryptEmail(string hash)
        {
            if (!contactMap.TryGetValue(hash, out var c) || c.EncryptedEmail is null) return null;
            try { return encryptor.Decrypt(c.EncryptedEmail); } catch { return null; }
        }

        string? DecryptName(string hash)
        {
            if (!contactMap.TryGetValue(hash, out var c) || c.EncryptedName is null) return null;
            try { return encryptor.Decrypt(c.EncryptedName); } catch { return null; }
        }

        return Results.Ok(new
        {
            records = result.Records.Select(e => new
            {
                id = e.Id,
                bucket = e.Bucket,
                emailHash = e.EmailHash,
                email = DecryptEmail(e.EmailHash),
                name = DecryptName(e.EmailHash),
                displayId = e.EmailHash.Length == 0 ? null : e.EmailHash[..Math.Min(16, e.EmailHash.Length)] + "...",
                permission = e.Permission,
                oldStatus = e.OldStatus?.ToString(),
                newStatus = e.NewStatus.ToString(),
                source = e.Source.ToString(),
                actorId = e.ActorId,
                issuedBy = e.IssuedBy,
                changedAt = e.ChangedAt,
                customFields = e.CustomFields,
                kind = e.Kind.ToString(),
                action = e.Action,
                parentId = e.ParentId,
                survey = surveys.TryGetValue(e.ParentId ?? e.Id, out var survey)
                    ? new { reason = survey.Label, offeredAt = survey.OfferedAt, submittedAt = survey.SubmittedAt }
                    : null
            }),
            total = result.Total,
            page = result.Page,
            pageSize = result.PageSize
        });
    }

    // Brand Identities

    private static IResult GetBrandIdentities([FromServices] BrandIdentityService brandService)
    {
        var identities = brandService.GetAll().Select(i => new
        {
            id = i.Id,
            name = i.Name,
            isDefault = i.IsDefault,
            settings = JsonSerializer.Deserialize<object>(i.Settings) ?? new { },
            buckets = i.BucketMappings.Select(b => b.Bucket).ToList(),
            updatedAt = i.UpdatedAt
        });
        return Results.Ok(identities);
    }

    private static async Task<IResult> CreateBrandIdentity(
        [FromBody] BrandIdentityCreateRequest request,
        [FromServices] BrandIdentityService brandService,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 100)
            return Results.BadRequest(new { error = "Name is required and must be 100 characters or fewer." });

        var identity = await brandService.CreateAsync(request.Name.Trim(), ct);
        return Results.Ok(new { id = identity.Id, name = identity.Name, isDefault = identity.IsDefault });
    }

    private static async Task<IResult> UpdateBrandIdentity(
        int id,
        [FromBody] BrandIdentityUpdateRequest request,
        [FromServices] BrandIdentityService brandService,
        CancellationToken ct)
    {
        var existing = brandService.GetById(id);
        if (existing is null)
            return Results.NotFound(new { error = "Brand identity not found." });

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 100)
            return Results.BadRequest(new { error = "Name is required and must be 100 characters or fewer." });

        if (existing.IsDefault && request.Name.Trim() != existing.Name)
            return Results.BadRequest(new { error = "The Default identity cannot be renamed." });

        var settings = request.Settings ?? new BrandIdentitySettings();
        if (existing.IsDefault)
            settings = settings with { PrimaryAccent = null, SurfaceColour = null };

        var settingsError = ValidateIdentitySettings(settings);
        if (settingsError is not null)
            return Results.BadRequest(new { error = settingsError });

        var settingsJson = request.Settings is null ? "{}" : JsonSerializer.Serialize(settings);
        var updated = await brandService.UpdateAsync(id, request.Name.Trim(), settingsJson, ct);
        return Results.Ok(new { id = updated.Id, name = updated.Name, updatedAt = updated.UpdatedAt });
    }

    private static async Task<IResult> DeleteBrandIdentity(
        int id,
        [FromServices] BrandIdentityService brandService,
        CancellationToken ct)
    {
        if (brandService.GetById(id) is null)
            return Results.NotFound(new { error = "Brand identity not found." });

        try
        {
            await brandService.DeleteAsync(id, ct);
            return Results.Ok(new { message = "Brand identity deleted." });
        }
        catch (InvalidOperationException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    }

    private static async Task<IResult> AssignBrandIdentityBuckets(
        int id,
        [FromBody] BrandIdentityBucketsRequest request,
        [FromServices] BrandIdentityService brandService,
        CancellationToken ct)
    {
        if (brandService.GetById(id) is null)
            return Results.NotFound(new { error = "Brand identity not found." });

        var cleaned = (request.Buckets ?? [])
            .Select(b => b?.Trim() ?? "")
            .Where(b => b.Length > 0)
            .Distinct()
            .ToList();

        if (cleaned.Any(b => b.Length > 100))
            return Results.BadRequest(new { error = "Bucket names must be 100 characters or fewer." });

        if (cleaned.Count > 200)
            return Results.BadRequest(new { error = "Cannot assign more than 200 buckets to one identity." });

        await brandService.AssignBucketsAsync(id, cleaned, ct);
        return Results.Ok(new { message = "Buckets assigned." });
    }

    private static string? ValidateIdentitySettings(BrandIdentitySettings s)
    {
        if (s.Theme is not null && !_allowedThemes.Contains(s.Theme))
            return "theme must be 'system', 'light', or 'dark'.";

        if (s.PrimaryAccent is not null && !_hexColour.IsMatch(s.PrimaryAccent))
            return "primaryAccent must be a 6-digit hex colour (e.g. #6366f1).";

        if (s.SurfaceColour is not null && !_hexColour.IsMatch(s.SurfaceColour))
            return "surfaceColour must be a 6-digit hex colour (e.g. #ffffff).";

        if (s.Font is not null && !_allowedFonts.Contains(s.Font))
            return $"font must be one of: {string.Join(", ", _allowedFonts)}.";

        if (s.PageTitle?.Length > 200) return "pageTitle must be 200 characters or fewer.";
        if (s.BrowserTitle?.Length > 200) return "browserTitle must be 200 characters or fewer.";
        if (s.EmailTitle?.Length > 200) return "emailTitle must be 200 characters or fewer.";
        if (s.ConfirmTitle?.Length > 200) return "confirmTitle must be 200 characters or fewer.";
        if (s.PageBody?.Length > 1000) return "pageBody must be 1000 characters or fewer.";
        if (s.EmailBody?.Length > 1000) return "emailBody must be 1000 characters or fewer.";
        if (s.ConfirmMsg?.Length > 1000) return "confirmMsg must be 1000 characters or fewer.";
        if (s.Footer?.Length > 500) return "footer must be 500 characters or fewer.";

        if (s.Logo is not null)
        {
            if (!_allowedLogoTypes.Contains(s.Logo.Type))
                return "logo.type must be 'base64', 'objectStorage', or 'url'.";

            if (s.Logo.Type is "url" or "objectStorage" && string.IsNullOrWhiteSpace(s.Logo.Url))
                return $"logo.url is required when logo type is '{s.Logo.Type}'.";

            if (s.Logo.Type == "base64")
            {
                if (string.IsNullOrWhiteSpace(s.Logo.Data))
                    return "logo.data is required when logo type is 'base64'.";
                if (!s.Logo.Data.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                    return "logo.data must be an image data URI.";
            }
        }

        return null;
    }

    private static readonly Dictionary<string, string> LogoExtensions = new()
    {
        ["image/png"] = ".png",
        ["image/jpeg"] = ".jpg",
        ["image/webp"] = ".webp",
        ["image/gif"] = ".gif",
    };

    private static async Task<IResult> UploadLogo(
        HttpContext context,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] IObjectStorageService objectStorage)
    {
        if (!context.Request.HasFormContentType)
            return Results.BadRequest(new { error = "Multipart form required." });

        var form = await context.Request.ReadFormAsync();
        var file = form.Files.GetFile("file");
        var base64Data = form["base64"].FirstOrDefault();

        const long maxBytes = 2 * 1024 * 1024;

        // Object storage path
        var sysConfig = configService.Get();
        if (sysConfig.ObjectStorage && file is not null)
        {
            if (ValidateObjectStorage(sysConfig) is { } storageError)
                return Results.BadRequest(new { error = $"Upload failed. {storageError}" });

            if (file.Length > maxBytes)
                return Results.BadRequest(new { error = "File exceeds 2 MB limit." });

            // Raster formats: object storage serves files from its own origin, where an SVG runs script.
            var contentType = file.ContentType.ToLowerInvariant();
            if (!LogoExtensions.TryGetValue(contentType, out var ext))
                return Results.BadRequest(new { error = "Upload failed. Use a PNG, JPEG, WebP or GIF image." });

            var key = $"logos/{Guid.NewGuid():N}{ext}";
            using var stream = file.OpenReadStream();
            var url = await objectStorage.UploadAsync(key, stream, contentType);
            return Results.Ok(new { type = "objectStorage", url });
        }

        // Base64 path (no object storage configured)
        if (!string.IsNullOrEmpty(base64Data))
        {
            if (base64Data.Length > maxBytes * 2)
                return Results.BadRequest(new { error = "Image data exceeds 2 MB limit." });

            if (!base64Data.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Only image data URIs are accepted." });

            return Results.Ok(new { type = "base64", data = base64Data });
        }

        return Results.BadRequest(new { error = "Provide a file (with object storage) or a base64 data URI." });
    }
}

/// <summary>Error body. <c>traceId</c> is set on server errors and matches the server log.</summary>
public sealed record ApiError(IReadOnlyList<ApiErrorDetail> Errors)
{
    /// <summary>Error body with one error.</summary>
    public ApiError(string code, string message, int? index = null) : this([new ApiErrorDetail(code, message, index)]) { }

    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => false;

    [System.ComponentModel.Description("Request trace id. Matches the server log.")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TraceId { get; init; }

    /// <summary>500 response with an <see cref="ApiError"/> body that includes the request trace id.</summary>
    public static IResult ServerError() => new ServerErrorResult();

    /// <summary>400 response with a code and an optional batch item index.</summary>
    public static IResult BadRequest(string code, string message, int? index = null) =>
        Results.BadRequest(new ApiError(code, message, index));

    /// <summary>409 response with a code and an optional batch item index.</summary>
    public static IResult Conflict(string code, string message, int? index = null) =>
        Results.Conflict(new ApiError(code, message, index));

    /// <summary>Body for a response that has a status code and no body of its own.</summary>
    public static ApiError ForStatus(int status) => status switch
    {
        400 => new(ApiErrorCode.InvalidRequest, "The request is malformed. Send valid JSON with the documented fields."),
        401 => new(ApiErrorCode.Unauthorized, "Authentication required. Send the API key as a Bearer token."),
        403 => new(ApiErrorCode.Forbidden, "Access denied. The credential lacks the permission for this request."),
        404 => new(ApiErrorCode.NotFound, "No resource matches the request. Check the method, path and Content-Type header."),
        405 => new(ApiErrorCode.MethodNotAllowed, "The HTTP method is not allowed for this path."),
        413 => new(ApiErrorCode.PayloadTooLarge, "The request body is too large."),
        415 => new(ApiErrorCode.UnsupportedMediaType, "Unsupported content type. Send the body as application/json."),
        429 => new(ApiErrorCode.RateLimited, "Rate limit exceeded. Retry after the number of seconds in the Retry-After header."),
        >= 500 => new(ApiErrorCode.ServerError, "The server failed to process the request. Retry later."),
        _ => new(ApiErrorCode.RequestFailed, "The request failed.")
    };

    internal static Task WriteServerErrorAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        return context.Response.WriteAsJsonAsync(new ApiError(ApiErrorCode.ServerError, "The server failed to process the request. Retry later or report the trace id.")
        { TraceId = System.Diagnostics.Activity.Current?.Id ?? context.TraceIdentifier });
    }

    private sealed class ServerErrorResult : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext) => WriteServerErrorAsync(httpContext);
    }
}

/// <summary>One error of an <see cref="ApiError"/> body.</summary>
public sealed record ApiErrorDetail(
    [property: System.ComponentModel.Description("Stable error code. Handle unknown codes by HTTP status.")] string Code,
    [property: System.ComponentModel.Description("What failed and what to do.")] string Message,
    [property: System.ComponentModel.Description("Zero-based position of the failing item in a batch request."), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Index = null);

/// <summary>Values of <see cref="ApiErrorDetail.Code"/>. Extend-only: a released code never changes meaning.</summary>
public static class ApiErrorCode
{
    public const string InvalidRequest = "invalid_request";
    public const string InvalidBucket = "invalid_bucket";
    public const string InvalidEmail = "invalid_email";
    public const string InvalidPermission = "invalid_permission";
    public const string InvalidStatus = "invalid_status";
    public const string InvalidName = "invalid_name";
    public const string InvalidCustomFields = "invalid_custom_fields";
    public const string InvalidLanguage = "invalid_language";
    public const string InvalidExpiry = "invalid_expiry_days";
    public const string InvalidLimit = "invalid_limit";
    public const string InvalidCursor = "invalid_cursor";
    public const string TooManyItems = "too_many_items";
    public const string TooManyRows = "too_many_rows";
    public const string BucketArchived = "bucket_archived";
    public const string WriteConflict = "write_conflict";
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string MethodNotAllowed = "method_not_allowed";
    public const string PayloadTooLarge = "payload_too_large";
    public const string UnsupportedMediaType = "unsupported_media_type";
    public const string RateLimited = "rate_limited";
    public const string ServerError = "server_error";
    public const string RequestFailed = "request_failed";
    public const string ConsentRequired = "consent_required";
    public const string OriginNotAllowed = "origin_not_allowed";

    /// <summary>Codes per HTTP status, listed in the OpenAPI response descriptions.</summary>
    internal static readonly IReadOnlyDictionary<int, string> ByStatus = new Dictionary<int, string>
    {
        [400] = "`invalid_request`, `invalid_<field>`, `too_many_items`, `consent_required`",
        [401] = "`unauthorized`",
        [403] = "`forbidden`, `origin_not_allowed`",
        [404] = "`not_found`",
        [409] = "`bucket_archived`, `write_conflict` (safe to retry)",
        [422] = "`too_many_rows`",
        [429] = "`rate_limited`",
        [500] = "`server_error`"
    };
}

/// <summary>Bucket with its permissions and record counts.</summary>
public sealed record BucketSummary(
    string Name,
    [property: System.ComponentModel.Description("Records in the bucket: one per contact.")] int TotalRecords,
    [property: System.ComponentModel.Description("Consents in the bucket: one per record and permission.")] int TotalConsents,
    [property: System.ComponentModel.Description("Consents with status `opted_in`.")] int OptedInConsents,
    [property: System.ComponentModel.Description("Consents with status `opted_out`, including unconfirmed double opt-ins.")] int OptedOutConsents,
    IReadOnlyList<string> Permissions,
    [property: System.ComponentModel.Description("Archived buckets reject consent changes and new links.")] bool IsArchived);

/// <summary>All buckets, ordered by name.</summary>
public sealed record BucketListResponse(IReadOnlyList<BucketSummary> Buckets)
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

/// <summary>Success body without data.</summary>
public sealed record ApiMessage(string Message)
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

/// <summary>Consent records of one bucket, with decrypted emails and names.</summary>
public sealed record BucketRecordsResponse(
    string Bucket,
    IReadOnlyList<EmailPermissions> Records,
    [property: System.ComponentModel.Description("Cursor for the next page: pass as `after`. Null on the last page.")]
    string? Next = null)
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

public sealed class OverrideConsentRequest
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxBucketLength), System.ComponentModel.DataAnnotations.RegularExpression(InputValidator.NamePattern)]
    public string Bucket { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.EmailAddress, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxEmailLength)]
    public string Email { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxPermissionLength), System.ComponentModel.DataAnnotations.RegularExpression(InputValidator.NamePattern)]
    public string Permission { get; set; } = string.Empty;
    // Documents the canonical values; the handler also accepts legacy OptedIn/OptedOut.
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.AllowedValues(ConsentStatusWire.OptedIn, ConsentStatusWire.OptedOut)]
    public string Status { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.MaxLength(250)]
    public string? Name { get; set; }
    [System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxCustomFields)]
    public Dictionary<string, string>? CustomFields { get; set; }
}

/// <summary>Batch of consent overrides. Items apply in order inside one transaction.</summary>
public sealed record OverrideConsentBatchRequest(
    [property: System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.Length(1, AdminEndpoints.MaxBatchItems)]
    IReadOnlyList<OverrideConsentRequest> Items,
    [property: System.ComponentModel.Description("If false: no consent webhooks are sent. Use it to import from the system the webhooks update. Default: true.")]
    bool Notify = true);

public sealed record SetSuppressionsRequest(
    [property: System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.Length(1, AdminEndpoints.MaxBatchItems)]
    IReadOnlyList<SuppressionItem> Items,
    [property: System.ComponentModel.Description("If false: no consent webhooks are sent. Use it to import from the system the webhooks update. Default: true.")]
    bool Notify = true);

/// <summary>One email and its suppression state.</summary>
public sealed record SuppressionItem(
    [property: System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.EmailAddress, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxEmailLength)]
    string Email,
    [property: System.ComponentModel.DataAnnotations.Required, System.ComponentModel.Description("True suppresses the email in every bucket. False lifts the suppression.")]
    bool? Suppressed);

/// <summary>Result of a suppression update.</summary>
public sealed record SetSuppressionsResponse([property: System.ComponentModel.Description("Emails whose suppression state changed.")] int Changed)
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

/// <summary>Result of a batch override.</summary>
public sealed record OverrideConsentBatchResponse([property: System.ComponentModel.Description("Consents set by the request: one per item.")] int UpdatedConsents)
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

public sealed class GenerateTokenRequest
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxBucketLength), System.ComponentModel.DataAnnotations.RegularExpression(InputValidator.NamePattern)]
    public string Bucket { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.EmailAddress, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxEmailLength)]
    public string Email { get; set; } = string.Empty;

    /// <summary>
    /// Permission states: {"newsletter": true, "marketing": false}
    /// true = OptedIn, false = OptedOut
    /// </summary>
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxPermissionsPerRequest)]
    public Dictionary<string, bool>? Permissions { get; set; }

    /// <summary>
    /// Allow the token to be reused multiple times until expiry.
    /// Default: true (can revisit preference page multiple times).
    /// </summary>
    public bool AllowReplay { get; set; } = true;

    /// <summary>
    /// Token expiry in days from generation.
    /// Default: 60 days.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Range(1, AdminEndpoints.MaxExpiryDays)]
    public int ExpiryDays { get; set; } = 60;

    /// <summary>
    /// When true, only creates consent records if they don't exist.
    /// Existing records are preserved, preventing ERP data from overwriting user preferences.
    /// Default: false (always upsert).
    /// </summary>
    public bool SkipPermissionUpdate { get; set; } = false;

    /// <summary>
    /// Language code for the preference page.
    /// Supported: "en", "de", "fr", "nl", "pl", "es", "it", "pt", "ja".
    /// Default: "en" (English).
    /// </summary>
    [System.ComponentModel.DataAnnotations.MaxLength(8)]
    public string Language { get; set; } = "en";

    /// <summary>
    /// Optional name to store alongside the email record. Encrypted at rest.
    /// </summary>
    [System.ComponentModel.DataAnnotations.MaxLength(250)]
    public string? Name { get; set; }

    /// <summary>
    /// Optional custom fields to store alongside the email record.
    /// These are returned when fetching bucket data via the API.
    /// Example: {"company": "Acme", "source": "webinar"}
    /// </summary>
    [System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxCustomFields)]
    public Dictionary<string, string>? CustomFields { get; set; }

    /// <summary>
    /// When true, bypasses the double opt-in confirmation email for this specific record,
    /// even if double opt-in is enabled for the bucket. Default: false (send emails).
    /// </summary>
    public bool SkipConfirmationEmail { get; set; } = false;
}

/// <summary>Preference links in request order.</summary>
public sealed record GenerateTokensResponse(IReadOnlyList<GenerateTokenResponse> Tokens)
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

public sealed class GenerateTokenResponse
{
    public string Token { get; set; } = string.Empty;
    public bool DoubleOptIn { get; set; }
    [System.ComponentModel.Description("Preference page URL for the mail footer.")]
    public string Url { get; set; } = string.Empty;
    [System.ComponentModel.Description("Value of the `List-Unsubscribe` mail header.")]
    public string ListUnsubscribe { get; set; } = string.Empty;
    [System.ComponentModel.Description("Value of the `List-Unsubscribe-Post` mail header.")]
    public string ListUnsubscribePost => "List-Unsubscribe=One-Click";
}

public sealed class CheckEmailRequest
{
    public string Email { get; set; } = string.Empty;
}

public sealed class BatchOverrideRequest
{
    public string Email { get; set; } = string.Empty;
    public string? Name { get; set; }
    /// <summary>
    /// Permission states: {"newsletter": "OptedIn", "marketing": "OptedOut"}
    /// </summary>
    public Dictionary<string, string> Permissions { get; set; } = [];
    public Dictionary<string, string>? CustomFields { get; set; }
}

public sealed class AddPermissionRequest
{
    public string Permission { get; set; } = string.Empty;
}

public sealed class WebhookConfigRequest
{
    public string Url { get; set; } = string.Empty;
    public string Method { get; set; } = "POST";
    public Dictionary<string, string>? Headers { get; set; }
    public string? BodyTemplate { get; set; }
    public bool BucketEvents { get; set; }
}

public sealed class BrandIdentityCreateRequest
{
    public string Name { get; set; } = string.Empty;
}

public sealed class BrandIdentityUpdateRequest
{
    public string? Name { get; set; }
    public BrandIdentitySettings? Settings { get; set; }
}

public sealed class BrandIdentityBucketsRequest
{
    public List<string>? Buckets { get; set; }
}
