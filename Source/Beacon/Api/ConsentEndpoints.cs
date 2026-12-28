using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Beacon.Core.Models;
using Beacon.Core.Security;
using Beacon.Core.Services;
using Beacon.Core.Validation;
using Beacon.Tokens;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Beacon.Localization;
using Beacon.Storage;
using Microsoft.EntityFrameworkCore;

namespace Beacon.Api;

public static class ConsentEndpoints
{
    private const string PermissionTag = "Permission Management";
    private const string PermissionControlTag = "Permission Control";

    public static void MapConsentEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapGet("/u/{token}", ShowPreferencePage)
            .WithName("ShowPreferencePage")
            .WithSummary("Show preference page")
            .WithTags(PermissionControlTag)
            .WithDescription("Opens the preference page from an email link. Recipients choose which mail they receive. `/api/tokens/generate` creates the links.")
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .Produces<string>(StatusCodes.Status404NotFound, "text/html")
            .Produces<string>(StatusCodes.Status409Conflict, "text/html")
            .Produces<string>(StatusCodes.Status410Gone, "text/html");

        routes.MapPost("/u/{token}", ProcessPreferenceUpdate)
            .WithName("ProcessPreferenceUpdate")
            .WithSummary("Save preferences")
            .WithTags(PermissionControlTag)
            .WithDescription("Saves a recipient's choices from the preference page. Each `pref_{permission}` left out is opted out; `action=unsubscribe_all` opts out of everything; `action=feedback` records the unsubscribe survey answer.")
            .Accepts<PreferenceUpdateForm>("application/x-www-form-urlencoded")
            .Produces<string>(StatusCodes.Status200OK, "text/html")
            .Produces<string>(StatusCodes.Status400BadRequest, "text/plain")
            .Produces<string>(StatusCodes.Status500InternalServerError, "text/plain")
            .Produces<string>(StatusCodes.Status404NotFound, "text/html")
            .Produces<string>(StatusCodes.Status409Conflict, "text/html")
            .Produces<string>(StatusCodes.Status410Gone, "text/html");

        // RFC 8058: mailbox providers POST without cookies. The signed token is the credential and the route can only opt out.
        routes.MapPost("/u/{token}/one-click", ProcessOneClick)
            .WithName("ProcessOneClickUnsubscribe")
            .WithSummary("One-click unsubscribe")
            .WithTags(PermissionControlTag)
            .WithDescription("Opts the link's email out of every permission in the link. Mailbox providers send it from the `List-Unsubscribe` header with the body `List-Unsubscribe=One-Click`. Expired links are accepted. `/api/tokens/generate` returns the header values.")
            .DisableAntiforgery()
            .Accepts<OneClickForm>("application/x-www-form-urlencoded", "multipart/form-data")
            .Produces(StatusCodes.Status200OK)
            .Produces<string>(StatusCodes.Status400BadRequest, "text/plain")
            .Produces<string>(StatusCodes.Status404NotFound, "text/html")
            .Produces<string>(StatusCodes.Status500InternalServerError, "text/plain");

        // A GET never changes consent: link scanners prefetch URLs.
        routes.MapGet("/u/{token}/one-click", (string token) => Results.Redirect($"/u/{Uri.EscapeDataString(token)}", permanent: false, preserveMethod: false))
            .ExcludeFromDescription();

        var api = routes.MapGroup("/api");
        // QUERY (RFC 9110 extension, OpenAPI 3.2) is a safe, idempotent read with a body; POST serves clients without QUERY support.
        foreach (var (method, operationId) in new[] { (HttpMethods.Post, "CheckConsent"), (HttpMethods.Query, "QueryConsent") })
        {
            api.MapMethods("/consent/check", [method], CheckConsent)
                .WithOperationId(operationId)
                .WithTags(PermissionTag)
                .RequireAuthorization("ConsentRead")
                .WithSummary("Check consent")
                .WithDescription("Looks up whether an email may receive mail for one permission. Unknown emails count as opted in; unconfirmed double opt-ins count as opted out.")
                .Produces<CheckConsentResponse>(StatusCodes.Status200OK)
                .Produces<ApiError>(StatusCodes.Status400BadRequest)
                .Produces<ApiError>(StatusCodes.Status401Unauthorized)
                .Produces<ApiError>(StatusCodes.Status403Forbidden);

            api.MapMethods("/consent/check/batch", [method], CheckConsentBatch)
                .WithOperationId(operationId + "Batch")
                .WithTags(PermissionTag)
                .RequireAuthorization("ConsentRead")
                .RequireRateLimiting("batch")
                .WithSummary("Check consent in bulk")
                .WithDescription($"Checks up to {AdminEndpoints.MaxBatchItems} email and permission pairs in one call. Use it to screen a send list before a mailing.")
                .Produces<CheckConsentBatchResponse>(StatusCodes.Status200OK)
                .Produces<ApiError>(StatusCodes.Status400BadRequest)
                .Produces<ApiError>(StatusCodes.Status401Unauthorized)
                .Produces<ApiError>(StatusCodes.Status403Forbidden);
        }


        routes.MapGet("/confirm/{token}", ConfirmSubscription)
            .WithName("ConfirmSubscription")
            .ExcludeFromDescription();
    }

    private static async Task<IResult> ShowPreferencePage(
        string token,
        HttpContext context,
        CancellationToken ct,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] TokenValidator validator,
        [FromServices] ConsentService consentService,
        [FromServices] TokenUsageRepository tokenUsageRepository,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] ISystemConfigurationService configService,
        [FromServices] BrandIdentityService brandService)
    {
        var result = validator.Validate(token);

        var lang = result.Payload?.Language ?? "en";

        if (result.IsExpired)
        {
            var expiredBrand = result.Payload is not null ? await ResolveBrandAsync(brandService, result.Payload.Bucket, ct) : null;
            return StatusPage("expired", lang, brand: expiredBrand);
        }

        if (!result.IsValid || result.Payload is null)
        {
            return StatusPage("invalid", "en");
        }

        var brand = await ResolveBrandAsync(brandService, result.Payload.Bucket, ct);

        if (await bucketRepository.IsArchivedAsync(result.Payload.Bucket.Trim().ToLowerInvariant()))
        {
            return StatusPage("archived", lang, brand: brand);
        }

        // A suppressed email is opted out everywhere: the page offers no choices a save cannot apply.
        if (await consentService.IsSuppressedAsync(result.Payload.Email))
        {
            return StatusPage("unsubscribed", lang, brand: brand);
        }

        // Only check token usage if replay is not allowed
        if (!result.Payload.AllowReplay)
        {
            var tokenHash = ComputeTokenHash(token);
            if (await tokenUsageRepository.IsTokenUsedAsync(tokenHash))
            {
                return StatusPage("already_processed", lang, brand: brand);
            }
        }

        if (context.Request.Query.TryGetValue(AssistQuery, out var assistSecret))
        {
            if (TokenGenerator.IsAssisted(result.Payload, assistSecret))
            {
                context.Response.Cookies.Append(AssistCookie, assistSecret.ToString(), new CookieOptions
                {
                    HttpOnly = true,
                    Secure = context.Request.IsHttps,
                    SameSite = SameSiteMode.Lax,
                    Path = $"/u/{token}",
                    Expires = result.Payload.ExpiresAtUtc
                });
            }

            // Strip the secret: a URL copied from the address bar must not bind another browser.
            var clean = QueryString.Create(context.Request.Query.Where(q => q.Key != AssistQuery));
            return Results.Redirect($"{context.Request.PathBase}{context.Request.Path}{clean}");
        }

        var permissionStates = new List<(string permission, bool optedIn)>();
        var allowDbLookup = configService.Get().AllowDbLookup;
        foreach (var permission in result.Payload.Permissions)
        {
            if (InputValidator.IsPermissionAllowed(permission))
            {
                bool optedIn;
                if (allowDbLookup)
                {
                    var status = await consentService.CheckAsync(result.Payload.Bucket, result.Payload.Email, permission);
                    optedIn = status == ConsentStatus.OptedIn;
                }
                else
                {
                    optedIn = true;
                }
                permissionStates.Add((permission, optedIn));
            }
        }

        var tokens = antiforgery.GetAndStoreTokens(context);

        var utmInputs = BuildUtmHiddenInputs(context.Request.Query);

        return Results.Content(GetPreferencePage(
            token,
            result.Payload.Email,
            permissionStates,
            tokens.RequestToken!,
            tokens.FormFieldName,
            result.Payload.Language,
            utmInputs,
            brand,
            IsAssisted(context, result.Payload) ? result.Payload.Issuer ?? "admin" : null), "text/html");
    }

    private static async Task<IResult> ProcessPreferenceUpdate(
        string token,
        HttpContext context,
        CancellationToken ct,
        [FromServices] IAntiforgery antiforgery,
        [FromServices] TokenValidator validator,
        [FromServices] ConsentService consentService,
        [FromServices] IConsentRepository consentRepository,
        [FromServices] IWebhookService webhookService,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] EmailHasher emailHasher,
        [FromServices] TokenUsageRepository tokenUsageRepository,
        [FromServices] AdminNotificationService notifications,
        [FromServices] ISystemConfigurationService sysConfig,
        [FromServices] BrandIdentityService brandService,
        [FromServices] SurveyRepository surveys,
        ILogger<Program> logger)
    {
        if (!await antiforgery.IsRequestValidAsync(context))
        {
            return Results.BadRequest("Invalid antiforgery token.");
        }

        var result = validator.Validate(token);

        var lang = result.Payload?.Language ?? "en";

        if (result.IsExpired)
        {
            return StatusPage("expired", lang);
        }

        if (!result.IsValid || result.Payload is null)
        {
            return StatusPage("invalid", "en");
        }

        var brand = await ResolveBrandAsync(brandService, result.Payload.Bucket, ct);
        var normalizedBucket = result.Payload.Bucket.Trim().ToLowerInvariant();
        var form = await context.Request.ReadFormAsync(ct);
        var action = form["action"].ToString();

        // Spent single-use links accept feedback: TryRecordAsync requires an opt-out of the token's own email.
        if (action == "feedback")
            return await RecordFeedbackAsync(context, antiforgery, surveys, emailHasher, form, token, result.Payload, normalizedBucket, brand, ct);

        if (await bucketRepository.IsArchivedAsync(normalizedBucket))
        {
            return StatusPage("archived", lang, brand: brand);
        }

        if (await consentService.IsSuppressedAsync(result.Payload.Email))
        {
            return StatusPage("unsubscribed", lang, brand: brand);
        }

        var utmCustomFields = sysConfig.Get().EnableUtmTracking ? BuildUtmCustomFields(context) : null;
        var issuer = result.Payload.Issuer;
        var assisted = IsAssisted(context, result.Payload);
        var source = assisted ? ConsentSource.AdminLink : ConsentSource.Url;
        var actor = assisted ? issuer : null;
        // Read before the consent write: rendering after commit makes no database call.
        SurveyReason[] reasons = assisted ? [] : await surveys.GetActiveReasonsAsync(normalizedBucket, ct);

        try
        {
            using var transaction = await consentService.BeginTransactionAsync();

            // Claim inside the transaction: a concurrent use fails the unique key, a failed update releases the claim.
            if (!result.Payload.AllowReplay
                && !await tokenUsageRepository.TryMarkUsedAsync(ComputeTokenHash(token), result.Payload.ExpiresAtUtc))
            {
                return StatusPage("already_processed", lang, brand: brand);
            }

            var unsubscribeAll = action == "unsubscribe_all";
            var validPermissions = result.Payload.Permissions
                .Where(InputValidator.IsPermissionAllowed)
                .ToArray();
            var optedOut = new List<ConsentAuditEntry>();
            var keptIn = new List<string>();
            if (unsubscribeAll)
            {
                optedOut.AddRange(await consentService.ProcessOptOutAsync(
                    result.Payload.Bucket, result.Payload.Email, validPermissions, token,
                    source, utmCustomFields, actor, issuer));
            }
            else
            {
                foreach (var permission in validPermissions)
                {
                    if (!form.ContainsKey($"pref_{permission}"))
                    {
                        optedOut.AddRange(await consentService.ProcessOptOutAsync(
                            result.Payload.Bucket, result.Payload.Email, [permission], token,
                            source, utmCustomFields, actor, issuer));
                        continue;
                    }

                    // Pending confirmations require the emailed link.
                    if (await consentService.CheckAsync(result.Payload.Bucket, result.Payload.Email, permission)
                        == ConsentStatus.PendingConfirmation)
                        continue;

                    await consentService.OverrideAsync(
                        result.Payload.Bucket, result.Payload.Email, permission, ConsentStatus.OptedIn,
                        actorId: actor, source: source, issuedBy: issuer);
                    keptIn.Add(permission);
                }
            }

            await consentService.CommitTransactionAsync();

            // Fire one webhook with full permission snapshot.
            await TriggerWebhookSafe(webhookService, consentRepository, emailHasher,
                result.Payload.Bucket, result.Payload.Email, null);
            await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(result.Payload.Bucket));

            var status = unsubscribeAll ? "unsubscribed" : "updated";
            var changedPermissions = optedOut.Select(change => change.Permission).ToArray();
            // One survey per opt-out, keyed by the first changed permission in ordinal order.
            string? survey = null;
            if (reasons.Length > 0 && optedOut.MinBy(change => change.Permission, StringComparer.Ordinal) is { } anchor)
            {
                try
                {
                    await surveys.OfferAsync(anchor.Id, ct);
                    survey = SurveyForm(context, antiforgery, token, anchor.Id, reasons, lang);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Consent is committed; the confirmation renders without the survey.
                    logger.LogWarning(ex, "Unsubscribe survey omitted for bucket {Bucket}", anchor.Bucket);
                }
            }
            return StatusPage(status, lang, changedPermissions, [.. keptIn], brand, survey);
        }
        catch
        {
            return Results.Text("Update failed. Try again later.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> ProcessOneClick(
        string token,
        HttpContext context,
        CancellationToken ct,
        [FromServices] TokenValidator validator,
        [FromServices] ConsentService consentService,
        [FromServices] IConsentRepository consentRepository,
        [FromServices] IWebhookService webhookService,
        [FromServices] EmailHasher emailHasher,
        [FromServices] AdminNotificationService notifications,
        [FromServices] BucketRepository bucketRepository,
        ILogger<Program> logger)
    {
        if (!context.Request.HasFormContentType)
            return Results.Text("Body must be List-Unsubscribe=One-Click.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
        var form = await context.Request.ReadFormAsync(ct);
        if (form.Count != 1 || form["List-Unsubscribe"].ToString() != "One-Click")
            return Results.Text("Body must be List-Unsubscribe=One-Click.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);

        // Expiry is ignored: an opt-out from an old mail must still work, and the route cannot opt in.
        var result = validator.Validate(token);
        if (result is not { Payload: { } payload } || !(result.IsValid || result.IsExpired))
            return StatusPage("invalid", "en");

        // Archived buckets accept no consent writes. Mailbox providers require a 2xx response.
        if (await bucketRepository.IsArchivedAsync(payload.Bucket.Trim().ToLowerInvariant()))
            return Results.Ok();

        var permissions = payload.Permissions.Where(InputValidator.IsPermissionAllowed).ToArray();
        try
        {
            using var transaction = await consentService.BeginTransactionAsync();
            await consentService.ProcessOptOutAsync(payload.Bucket, payload.Email, permissions, token, ConsentSource.OneClick, issuedBy: payload.Issuer);
            await consentService.CommitTransactionAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "One-click unsubscribe failed for bucket {Bucket}", payload.Bucket);
            return Results.Text("Unsubscribe failed. Try again later.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status500InternalServerError);
        }

        await TriggerWebhookSafe(webhookService, consentRepository, emailHasher, payload.Bucket, payload.Email, null);
        await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(payload.Bucket));
        return Results.Ok();
    }

    private static async Task TriggerWebhookSafe(
        IWebhookService webhookService,
        IConsentRepository repository,
        EmailHasher emailHasher,
        string bucket,
        string email,
        string? customFieldsJson)
    {
        try
        {
            var normalizedBucket = bucket.Trim().ToLowerInvariant();
            var normalizedEmail = email.Trim().ToLowerInvariant();
            var emailHash = emailHasher.Hash(normalizedEmail);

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
                Email = normalizedEmail,
                EmailHash = emailHash,
                Permissions = permissions,
                CustomFields = customFieldsJson
            };

            await webhookService.TriggerWebhookAsync(normalizedBucket, data);
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Webhook trigger failed for bucket {Bucket}; non-fatal", bucket);
        }
    }

    internal static async Task<IResult> ConfirmSubscription(
        string token,
        CancellationToken ct,
        [FromServices] EmailQueueRepository emailQueue,
        [FromServices] ConsentService consentService,
        [FromServices] Encryptor encryptor,
        [FromServices] BrandIdentityService brandService,
        [FromServices] BucketRepository bucketRepository,
        [FromServices] AdminNotificationService notifications)
    {
        var entry = await emailQueue.GetByConfirmationTokenAsync(token);
        if (entry is null)
            return StatusPage("invalid", "en");

        var lang = entry.Language ?? "en";
        var brand = await ResolveBrandAsync(brandService, entry.Bucket, ct);

        if (await bucketRepository.IsArchivedAsync(entry.Bucket))
            return StatusPage("archived", lang, brand: brand);

        using var transaction = await consentService.BeginTransactionAsync();

        // Claim first: the status guard admits one confirmation per open, unexpired entry.
        var now = DateTime.UtcNow;
        if (!await emailQueue.MarkConfirmedAsync(entry.Id, now))
        {
            var page = entry.Status is EmailQueueStatus.Cancelled or EmailQueueStatus.Expired || entry.ExpiresAt <= now ? "expired" : "already_processed";
            return StatusPage(page, lang, brand: brand);
        }

        var email = encryptor.Decrypt(entry.EncryptedEmail);

        // Split permissions in case they are grouped (comma-separated)
        var permissions = entry.Permission.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var permission in permissions)
        {
            await consentService.OverrideAsync(entry.Bucket, email, permission, ConsentStatus.OptedIn,
                source: ConsentSource.Api);
        }

        await consentService.CommitTransactionAsync();
        await notifications.PublishConsentUpdateAsync(new ConsentUpdateNotification(entry.Bucket));

        // Suppressed emails check as opted out: the confirmed page is not shown.
        if (await consentService.IsSuppressedAsync(email))
            return StatusPage("unsubscribed", lang, brand: brand);
        return StatusPage("confirmed", lang, brand: brand);
    }

    private static async Task<IResult> CheckConsent(
        [FromBody] CheckConsentRequest request,
        [FromServices] ConsentService consentService)
    {
        if (ValidateCheck(request) is { } invalid)
            return Results.BadRequest(invalid);

        var status = await consentService.CheckAsync(request.Bucket, request.Email, request.Permission);
        return Results.Ok(new CheckConsentResponse { Status = status.ToWire() });
    }

    private static async Task<IResult> CheckConsentBatch(
        [FromBody] CheckConsentBatchRequest request,
        [FromServices] ConsentService consentService,
        CancellationToken ct)
    {
        if (request.Items is not { Count: > 0 } items)
            return ApiError.BadRequest(ApiErrorCode.InvalidRequest, "At least one item is required.");
        if (items.Count > AdminEndpoints.MaxBatchItems)
            return ApiError.BadRequest(ApiErrorCode.TooManyItems, $"A batch accepts at most {AdminEndpoints.MaxBatchItems} items. Split the request.");

        for (var i = 0; i < items.Count; i++)
        {
            if (ValidateCheck(items[i], i) is { } invalid)
                return Results.BadRequest(invalid);
        }

        var statuses = await consentService.CheckBatchAsync(items.Select(i => (i.Bucket, i.Email, i.Permission)).ToList(), ct);
        return Results.Ok(new CheckConsentBatchResponse(items.Select((item, i) => new CheckConsentBatchResult(item.Bucket, item.Email, item.Permission, statuses[i].ToWire())).ToList()));
    }

    // Null when the item is valid.
    private static ApiError? ValidateCheck(CheckConsentRequest? request, int? index = null)
    {
        if (request is null)
            return new ApiError(ApiErrorCode.InvalidRequest, "Item is required.", index);
        if (InputValidator.ValidateBucket(request.Bucket) is { IsValid: false } bucket)
            return new ApiError(ApiErrorCode.InvalidBucket, bucket.Error, index);
        if (InputValidator.ValidateEmail(request.Email) is { IsValid: false } email)
            return new ApiError(ApiErrorCode.InvalidEmail, email.Error, index);
        if (InputValidator.ValidatePermission(request.Permission) is { IsValid: false } permission)
            return new ApiError(ApiErrorCode.InvalidPermission, permission.Error, index);
        return null;
    }

    private static string ComputeTokenHash(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string FormatPermission(string permission)
    {
        if (string.IsNullOrEmpty(permission)) return string.Empty;

        // Convert snake_case or kebab-case to Title Case
        var words = permission.Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w =>
            char.ToUpper(w[0]) + (w.Length > 1 ? w[1..] : string.Empty)));
    }

    /// <summary>Spacing, type and status tokens shared with the admin stylesheet (wwwroot/css/site.css).</summary>
    /// <summary>Drawn status icon on a 24px grid with a 2px stroke, sized by the parent font-size.</summary>
    internal static string StatusIcon(string kind) =>
        "<svg width=\"1em\" height=\"1em\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\" aria-hidden=\"true\">"
        + kind switch
        {
            "success" => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path pathLength=\"1\" d=\"m9 12 2 2 4-4\"/>",
            "declined" => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path pathLength=\"1\" d=\"m9 9 6 6\"/><path pathLength=\"1\" d=\"m15 9-6 6\"/>",
            "error" => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"m15 9-6 6M9 9l6 6\"/>",
            "warning" => "<path d=\"m21.73 18-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3\"/><path d=\"M12 9v4M12 17h.01\"/>",
            _ => "<circle cx=\"12\" cy=\"12\" r=\"10\"/><path d=\"M12 16v-4M12 8h.01\"/>"
        }
        + "</svg>";

    internal const string SharedStyleTokens = """
        :root {
          --space-1: 0.25rem; --space-1-5: 0.375rem; --space-2: 0.5rem; --space-2-5: 0.625rem;
          --space-3: 0.75rem; --space-3-5: 0.875rem; --space-4: 1rem; --space-5: 1.25rem;
          --space-6: 1.5rem; --space-8: 2rem;
          --text-xs: 0.75rem; --text-sm: 0.8125rem; --text-base: 0.875rem; --text-md: 1rem;
          --text-lg: 1.125rem; --text-xl: 1.25rem;
          --duration-fast: 0.15s; --duration: 0.2s;
          --success: #15803d; --error: #b91c1c; --warning: #a16207; --info: #1d4ed8;
        }
        @media (prefers-color-scheme: dark) {
          :root { --success: #4ade80; --error: #f87171; --warning: #fbbf24; --info: #60a5fa; }
        }
        button, input, select, textarea { font: inherit; }
        """;

    private static string GetBaseStyles() => SharedStyleTokens + """
        :root {
          --bg: #ffffff;
          --fg: #09090b;
          --accent: hsl(333 71% 47%);
          --accent-fg: #ffffff;
          --switch: color-mix(in srgb, var(--fg) 65%, transparent);
          --radius: 0.5rem;
          --max-width: 520px;
        }

        @media (prefers-color-scheme: dark) {
          :root {
            --bg: #09090b;
            --fg: #fafafa;
          }
        }

        * { box-sizing: border-box; }

        html, body {
          margin: 0;
          padding: 0;
          background: var(--bg);
          color: var(--fg);
          font-family: "IBM Plex Sans", system-ui, -apple-system, sans-serif;
          line-height: 1.5;
        }

        main {
          min-height: 100vh;
          display: flex;
          align-items: center;
          justify-content: center;
          padding: var(--space-6);
        }

        .card {
          width: 100%;
          max-width: var(--max-width);
          border: 1px solid color-mix(in srgb, var(--fg) 15%, transparent);
          border-radius: var(--radius);
          padding: var(--space-6);
        }

        h1 {
          font-size: var(--text-xl);
          margin: 0 0 var(--space-2);
          font-weight: 600;
          letter-spacing: -0.01em;
          user-select: none;
        }

        p {
          margin: 0 0 var(--space-6);
          color: color-mix(in srgb, var(--fg) 75%, transparent);
        }

        .icon {
          font-size: 3rem;
          margin-bottom: var(--space-4);
          user-select: none;
        }

        .icon svg { display: block; margin: 0 auto; }

        .icon.success { color: var(--success); }
        .icon.warning { color: var(--warning); }
        .icon.error { color: var(--error); }
        .icon.info { color: var(--info); }
        .icon.declined { color: color-mix(in srgb, var(--fg) 65%, transparent); }

        @media (prefers-reduced-motion: no-preference) {
          .card:has(.status-body) { animation: rise 400ms cubic-bezier(0.22, 1, 0.36, 1); }
          .icon:is(.success, .declined) path { animation: draw 320ms cubic-bezier(0.22, 1, 0.36, 1) 100ms backwards; }
          .icon.declined path + path { animation-delay: 200ms; }
        }
        @media (prefers-reduced-motion: reduce) {
          *, *::after { transition: none !important; }
        }
        @keyframes rise { from { opacity: 0; translate: 0 1rem; } }
        @keyframes draw {
          from { stroke-dasharray: 1; stroke-dashoffset: 1; opacity: 0; }
          20% { opacity: 1; }
          to { stroke-dasharray: 1; stroke-dashoffset: 0; }
        }

        .status-brand { margin: 0; padding: 0; }
        .status-brand:not(:empty) { margin-bottom: var(--space-6); padding-bottom: var(--space-5); border-bottom: 1px solid color-mix(in srgb, var(--fg) 10%, transparent); }
        .status-body { text-align: center; }
        .consent-button {
          appearance: none;
          border: none;
          width: 100%;
          padding: var(--space-3-5) var(--space-4);
          border-radius: var(--radius);
          background: var(--accent);
          color: var(--accent-fg);
          font-size: var(--text-md);
          font-weight: 500;
          cursor: pointer;
          transition: filter var(--duration-fast);
        }

        .consent-button:not(.secondary):hover { filter: brightness(0.88); }
        .consent-button:not(.secondary):active { filter: brightness(0.78); }
        .consent-button:focus-visible,
        .survey-form input:focus-visible { outline: 2px solid var(--fg); outline-offset: 3px; }

        .survey-form {
          text-align: start;
          padding-block-start: var(--space-5);
          border-block-start: 1px solid color-mix(in srgb, var(--fg) 10%, transparent);
        }

        .survey-form fieldset { border: 0; padding: 0; margin: 0 0 var(--space-5); min-inline-size: 0; }
        .survey-form legend { font-weight: 600; padding: 0; margin-block-end: var(--space-2); }

        .toggle {
          display: flex;
          align-items: center;
          justify-content: space-between;
          gap: var(--space-3);
          padding: var(--space-3-5) 0;
          border-top: 1px solid color-mix(in srgb, var(--fg) 10%, transparent);
        }

        .toggle:first-of-type { border-top: none; }

        .toggle label {
          font-size: var(--text-md);
          cursor: pointer;
          overflow-wrap: anywhere;
        }

        .toggle input {
          flex: none;
          margin: 0;
          appearance: none;
          width: 44px;
          height: 26px;
          border-radius: 999px;
          background: color-mix(in srgb, var(--fg) 20%, transparent);
          position: relative;
          cursor: pointer;
          transition: background 0.2s, filter 0.15s;
        }

        .toggle input::after {
          content: "";
          position: absolute;
          top: 3px;
          left: 3px;
          width: 20px;
          height: 20px;
          border-radius: 50%;
          background: var(--bg);
          transition: transform 0.2s ease;
        }

        .toggle input:checked { background: var(--switch); }
        .toggle input:checked::after { transform: translateX(18px); }
        .toggle input:focus-visible { outline: 2px solid var(--fg); outline-offset: 2px; }
        .toggle input:not(:checked):hover { background: color-mix(in srgb, var(--fg) 30%, transparent); }
        .toggle input:checked:hover { filter: brightness(0.88); }

        @media (pointer: coarse) {
          .toggle, .consent-button { min-block-size: 3rem; }
        }

        .brand-logo {
          display: block;
          max-width: 140px;
          max-height: 52px;
          width: auto;
          height: auto;
          margin: 0 0 var(--space-5);
          user-select: none;
        }
        """;

    private static Beacon.Localization.FormLocalization.ConsentPageStrings GetConsentPageStrings(string? lang) =>
        Beacon.Localization.FormLocalization.GetConsentPageStrings(lang);

    private static Beacon.Localization.FormLocalization.StatusStrings GetStatusStrings(string? lang) =>
        Beacon.Localization.FormLocalization.GetStatusStrings(lang);

    private const string AssistQuery = "assist";
    private const string AssistCookie = "beacon_assist";

    private static bool IsAssisted(HttpContext context, TokenPayload payload) =>
        TokenGenerator.IsAssisted(payload, context.Request.Cookies[AssistCookie]);

    private static string GetPreferencePage(
        string token,
        string email,
        List<(string permission, bool optedIn)> permissions,
        string antiforgeryToken,
        string formFieldName,
        string language = "en",
        string utmHiddenInputs = "",
        BrandIdentitySettings? brand = null,
        string? assistedBy = null)
    {
        var lang = Beacon.Localization.FormLocalization.Normalize(language);
        var assistHtml = assistedBy is null
            ? ""
            : $"""<p class="assist" role="status">You're viewing this as an admin. Any changes you make will be logged under your {WebUtility.HtmlEncode(assistedBy)} account. This link is valid for {AdminEndpoints.PreferenceLinkExpiryDays} day{(AdminEndpoints.PreferenceLinkExpiryDays == 1 ? "" : "s")}.</p>""";
        var t = GetConsentPageStrings(lang);

        var title = brand?.PageTitle is { Length: > 0 } pt ? pt : t.Title;
        var description = brand?.PageBody is { Length: > 0 } pb ? pb : t.Description;
        var footerText = brand?.Footer is { Length: > 0 } ft ? ft : t.PreferencesFor;
        var browserTitle = brand?.BrowserTitle is { Length: > 0 } bt ? bt : t.Title;

        var togglesHtml = new StringBuilder();
        foreach (var (permission, optedIn) in permissions)
        {
            var label = WebUtility.HtmlEncode(FormatPermission(permission));
            var name = WebUtility.HtmlEncode(permission);
            var checkedAttr = optedIn ? "checked" : "";
            togglesHtml.Append($$"""
                <div class="toggle">
                  <label for="pref_{{name}}">{{label}}</label>
                  <input type="checkbox" id="pref_{{name}}" name="pref_{{name}}" {{checkedAttr}} />
                </div>
                """);
        }

        var maskedEmail = MaskEmail(email);

        var theme = brand?.Theme ?? "system";
        var colorScheme = theme == "light" ? "light" : theme == "dark" ? "dark" : "light dark";
        var dataThemeAttr = theme is "light" or "dark" ? $" data-theme=\"{theme}\"" : "";

        // Brand CSS overrides injected after GetBaseStyles()
        var brandCss = BuildBrandCssOverrides(brand);
        var logoHtml = BuildPageLogoHtml(brand?.Logo);

        return Minify($$"""
            <!DOCTYPE html>
            <html lang="{{lang}}"{{dataThemeAttr}}>
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>{{WebUtility.HtmlEncode(browserTitle)}}</title>
              <meta name="color-scheme" content="{{colorScheme}}" />
              <link rel="stylesheet" href="/css/fonts.css" />
              <style>
                {{GetBaseStyles()}}
                {{brandCss}}

                .preferences { margin-bottom: var(--space-6); }

                button.secondary {
                  margin-top: var(--space-3);
                  background: color-mix(in srgb, var(--fg) 6%, transparent);
                  color: var(--fg);
                  transition: background var(--duration-fast);
                }

                button.secondary:hover {
                  background: color-mix(in srgb, var(--fg) 10%, transparent);
                }

                button.secondary:active {
                  background: color-mix(in srgb, var(--fg) 14%, transparent);
                }

                footer {
                  margin-top: var(--space-6);
                  font-size: var(--text-sm);
                  text-align: center;
                  color: color-mix(in srgb, var(--fg) 60%, transparent);
                }

                .email {
                  color: color-mix(in srgb, var(--fg) 70%, transparent);
                  word-break: break-all;
                }

                .select-none { user-select: none;}

                .assist {
                  margin-bottom: var(--space-4);
                  padding: var(--space-2-5) var(--space-3);
                  border-radius: var(--radius);
                  background: color-mix(in srgb, var(--accent) 12%, transparent);
                  font-size: var(--text-sm);
                }
              </style>
            </head>
            <body>
              <main>
                <section class="card">
                  {{logoHtml}}
                  <h1 class="select-none">{{WebUtility.HtmlEncode(title)}}</h1>
                  <p class="select-none">{{WebUtility.HtmlEncode(description)}}</p>
                  {{assistHtml}}

                  <form method="post" action="/u/{{WebUtility.HtmlEncode(token)}}">
                    <input name="{{formFieldName}}" type="hidden" value="{{antiforgeryToken}}" />
                    {{utmHiddenInputs}}
                    <div class="preferences">
                      {{togglesHtml}}
                    </div>

                    <button type="submit" class="consent-button" name="action" value="update">{{WebUtility.HtmlEncode(t.SaveButton)}}</button>
                    <button type="submit" name="action" value="unsubscribe_all" class="consent-button secondary">{{WebUtility.HtmlEncode(t.UnsubscribeButton)}}</button>
                  </form>

                  <footer class="select-none">
                    {{WebUtility.HtmlEncode(footerText)}}<br />
                    <span class="email">{{WebUtility.HtmlEncode(maskedEmail)}}</span>
                  </footer>
                </section>
              </main>
            </body>
            </html>
            """);
    }

    private static string BuildBrandCssOverrides(BrandIdentitySettings? brand)
    {
        if (brand is null) return string.Empty;
        var sb = new StringBuilder();

        // Sanitize at render time as well as on write: anything reaching the DB by another path
        // would otherwise be emitted verbatim and could close the <style> element.
        var accent = InputValidator.SanitizeCssColor(brand.PrimaryAccent, "");
        var surface = InputValidator.SanitizeCssColor(brand.SurfaceColour, "");
        var font = InputValidator.SanitizeCssFontFamily(brand.Font, "");

        var hasAccent = accent.Length > 0;
        var hasSurface = surface.Length > 0;
        var hasFont = font.Length > 0;
        var theme = brand.Theme is "light" or "dark" ? brand.Theme : "system";

        if (hasAccent || hasSurface)
        {
            sb.AppendLine(":root {");
            if (hasAccent)
            {
                sb.AppendLine($"  --accent: {accent};");
                sb.AppendLine($"  --accent-fg: {ContrastForeground(accent)};");
                sb.AppendLine("  --switch: var(--accent);");
            }
            else
            {
                sb.AppendLine("  --accent: var(--fg);");
                sb.AppendLine("  --accent-fg: var(--bg);");
            }
            if (hasSurface)
            {
                sb.AppendLine($"  --bg: {surface};");
                sb.AppendLine($"  --fg: {ContrastForeground(surface)};");
            }
            sb.AppendLine("}");
        }

        // font-family must target html,body directly — :root alone is overridden by the base body rule
        if (hasFont)
            sb.AppendLine($"html, body {{ font-family: \"{font}\", system-ui, -apple-system, sans-serif; }}");

        // Force theme: override media query with explicit values
        if (theme == "dark")
        {
            sb.AppendLine("@media (prefers-color-scheme: light) {");
            sb.AppendLine("  :root {");
            sb.AppendLine($"    --bg: {(hasSurface ? surface : "#09090b")};");
            sb.AppendLine($"    --fg: {(hasSurface ? ContrastForeground(surface) : "#fafafa")};");
            if (hasAccent)
            {
                sb.AppendLine($"    --accent: {accent};");
                sb.AppendLine($"    --accent-fg: {ContrastForeground(accent)};");
            }
            sb.AppendLine("  }");
            sb.AppendLine("}");
        }
        else if (theme == "light")
        {
            sb.AppendLine("@media (prefers-color-scheme: dark) {");
            sb.AppendLine("  :root {");
            sb.AppendLine($"    --bg: {(hasSurface ? surface : "#ffffff")} !important;");
            sb.AppendLine($"    --fg: {(hasSurface ? ContrastForeground(surface) : "#09090b")} !important;");
            if (hasAccent)
            {
                sb.AppendLine($"    --accent: {accent} !important;");
                sb.AppendLine($"    --accent-fg: {ContrastForeground(accent)} !important;");
            }
            sb.AppendLine("  }");
            sb.AppendLine("}");
        }

        return sb.ToString();
    }

    internal static string Minify(string content) =>
        string.Join("", content.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));

    private static string ContrastForeground(string hexBg)
    {
        // Simple luminance check: if bg is dark, use light fg; otherwise dark fg
        try
        {
            var hex = hexBg.TrimStart('#');
            if (hex.Length < 6) return "#111111";
            var r = Convert.ToInt32(hex[..2], 16);
            var g = Convert.ToInt32(hex[2..4], 16);
            var b = Convert.ToInt32(hex[4..6], 16);
            var luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255;
            return luminance > 0.5 ? "#111111" : "#ffffff";
        }
        catch { return "#111111"; }
    }

    private static string BuildPageLogoHtml(AssetObject? logo)
    {
        var src = logo?.Src;
        if (string.IsNullOrEmpty(src)) return "";
        return $"<img src=\"{WebUtility.HtmlEncode(src)}\" class=\"brand-logo\" alt=\"Logo\" />";
    }

    internal static async Task<BrandIdentitySettings?> ResolveBrandAsync(BrandIdentityService brandService, string bucket, CancellationToken ct = default)
    {
        var identity = await brandService.GetForBucketAsync(bucket, ct);
        if (string.IsNullOrEmpty(identity.Settings) || identity.Settings == "{}") return null;
        try { return JsonSerializer.Deserialize<BrandIdentitySettings>(identity.Settings); }
        catch { return null; }
    }

    // Link outcomes as HTTP status: an unknown link is not found, a spent or archived one is gone or conflicts
    internal static int StatusCodeFor(string status) => status switch
    {
        "invalid" => StatusCodes.Status404NotFound,
        "expired" or "archived" => StatusCodes.Status410Gone,
        "already_processed" => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status200OK
    };

    internal static IResult StatusPage(string status, string language = "en", string[]? optedOut = null, string[]? keptIn = null, BrandIdentitySettings? brand = null, string? survey = null) =>
        Results.Content(GetStatusPage(status, language, optedOut, keptIn, brand, survey), "text/html; charset=utf-8", statusCode: StatusCodeFor(status));

    private static async Task<IResult> RecordFeedbackAsync(HttpContext context, IAntiforgery antiforgery, SurveyRepository surveys,
        EmailHasher emailHasher, IFormCollection form, string token, TokenPayload payload, string bucket,
        BrandIdentitySettings? brand, CancellationToken ct)
    {
        var lang = payload.Language ?? "en";
        var copy = FormLocalization.GetSurveyStrings(lang);
        IResult Page(string message, string? retry = null, int statusCode = StatusCodes.Status200OK) =>
            Results.Content(GetStatusPage("unsubscribed", lang, brand: brand,
                survey: $"<p role=\"status\">{WebUtility.HtmlEncode(message)}</p>{retry}"),
                "text/html; charset=utf-8", statusCode: statusCode);

        _ = Guid.TryParse(form["survey"].ToString(), out var auditEntryId);
        _ = Guid.TryParse(form["reason"].ToString(), out var reasonId);
        var reasons = await surveys.GetActiveReasonsAsync(bucket, ct);
        if (reasons.SingleOrDefault(r => r.Id == reasonId) is not { } reason)
            return Page(copy.Unavailable);

        try
        {
            var emailHash = emailHasher.Hash(payload.Email.Trim().ToLowerInvariant());
            return Page(await surveys.TryRecordAsync(auditEntryId, bucket, emailHash, reason, ct) ? copy.Thanks : copy.Unavailable);
        }
        catch (Exception ex) when (ex is DbUpdateException or DbException)
        {
            return Page(copy.Retry, SurveyForm(context, antiforgery, token, auditEntryId, reasons, lang, reason.Id),
                StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static string SurveyForm(HttpContext context, IAntiforgery antiforgery, string token, Guid auditEntryId,
        SurveyReason[] reasons, string lang, Guid? selected = null)
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        var copy = FormLocalization.GetSurveyStrings(lang);
        var choices = string.Concat(reasons.Select(reason =>
            $"""<div class="toggle"><label for="reason_{reason.Id:N}">{WebUtility.HtmlEncode(reason.Label)}</label><input type="radio" id="reason_{reason.Id:N}" name="reason" value="{reason.Id}" required{(selected == reason.Id ? " checked" : "")}></div>"""));
        return $"""
            <form class="survey-form" method="post" action="{WebUtility.HtmlEncode($"{context.Request.PathBase}/u/{token}")}">
              <input type="hidden" name="{WebUtility.HtmlEncode(tokens.FormFieldName)}" value="{WebUtility.HtmlEncode(tokens.RequestToken)}">
              <input type="hidden" name="action" value="feedback">
              <input type="hidden" name="survey" value="{auditEntryId}">
              <fieldset><legend>{WebUtility.HtmlEncode(copy.Question)}</legend>{choices}</fieldset>
              <button class="consent-button" type="submit">{WebUtility.HtmlEncode(copy.Submit)}</button>
            </form>
            """;
    }

    internal static string GetStatusPage(string status, string language = "en", string[]? optedOut = null, string[]? keptIn = null, BrandIdentitySettings? brand = null, string? survey = null)
    {
        var lang = Beacon.Localization.FormLocalization.Normalize(language);
        var t = GetStatusStrings(lang);

        var (iconClass, title, message) = status switch
        {
            "expired" => ("warning", t.ExpiredTitle, t.ExpiredMsg),
            "invalid" => ("error", t.InvalidTitle, t.InvalidMsg),
            "already_processed" => ("info", t.ProcessedTitle, t.ProcessedMsg),
            "archived" => ("info", t.ArchivedTitle, t.ArchivedMsg),
            "unsubscribed" when optedOut is null => ("declined", t.UnsubTitle, ""),
            "unsubscribed" when optedOut.Length == 0 => ("success", t.UpdatedTitle, ""),
            "unsubscribed" => ("declined", t.UnsubTitle, $"{t.UnsubMsgPrefix} {FormatList(optedOut)}"),
            "updated" => ("success", t.UpdatedTitle, BuildUpdateMessage(t, optedOut, keptIn)),
            // ConfirmMsg is operator-supplied free text, not markup — encode it.
            "confirmed" => ("success",
                brand?.ConfirmTitle is { Length: > 0 } ct ? ct : t.ConfirmedTitle,
                brand?.ConfirmMsg is { Length: > 0 } cm ? WebUtility.HtmlEncode(cm) : t.ConfirmedMsg),
            _ => ("success", t.SuccessTitle, t.SuccessMsg)
        };

        var brandCss = BuildBrandCssOverrides(brand);
        var logoHtml = BuildPageLogoHtml(brand?.Logo);
        var dataThemeAttr = brand?.Theme switch { "dark" => " data-theme=\"dark\"", "light" => " data-theme=\"light\"", _ => "" };
        var colorSchemeMeta = brand?.Theme switch { "dark" => "dark", "light" => "light", _ => "light dark" };

        return Minify($$"""
            <!DOCTYPE html>
            <html lang="{{lang}}"{{dataThemeAttr}}>
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>{{WebUtility.HtmlEncode(title)}}</title>
              <meta name="color-scheme" content="{{colorSchemeMeta}}" />
              <link rel="stylesheet" href="/css/fonts.css" />
              <style>{{GetBaseStyles()}}{{brandCss}}</style>
            </head>
            <body>
              <main>
                <section class="card">
                  <div class="status-brand">{{logoHtml}}</div>
                  <div class="status-body">
                    <div class="icon {{iconClass}}">{{StatusIcon(iconClass)}}</div>
                    <h1>{{WebUtility.HtmlEncode(title)}}</h1>
                    {{(message.Length > 0 ? $"<p>{message}</p>" : "")}}
                    {{survey}}
                  </div>
                </section>
              </main>
            </body>
            </html>
            """);
    }

    private static string MaskEmail(string email)
    {
        var atIndex = email.IndexOf('@');
        if (atIndex <= 1) return email;

        var local = email[..atIndex];
        var domain = email[atIndex..];

        if (local.Length <= 2)
            return local[0] + "***" + domain;

        return local[0] + "***" + local[^1] + domain;
    }

    private static string FormatList(string[]? items)
    {
        if (items is null || items.Length == 0) return "";
        return string.Join(", ", items.Select(p => FormatPermission(p)));
    }

    private static string BuildUpdateMessage(Beacon.Localization.FormLocalization.StatusStrings t, string[]? optedOut, string[]? keptIn)
    {
        var parts = new List<string>();
        if (optedOut?.Length > 0)
            parts.Add($"{t.UpdatedOptOutPrefix} {FormatList(optedOut)}");
        if (keptIn?.Length > 0)
            parts.Add($"{t.UpdatedOptInPrefix} {FormatList(keptIn)}");
        return string.Join("<br><br>", parts);
    }

    private static readonly string[] UtmKeys = ["utm_source", "utm_medium", "utm_campaign", "utm_content", "utm_term"];

    private static string? BuildUtmCustomFields(HttpContext context)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Read from query string (GET) and form body (POST hidden inputs)
        foreach (var key in UtmKeys)
        {
            var value = context.Request.Query[key].FirstOrDefault()
                ?? context.Request.Form[key].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(value))
                fields[key] = value;
        }

        return fields.Count > 0
            ? System.Text.Json.JsonSerializer.Serialize(fields)
            : null;
    }

    private static string BuildUtmHiddenInputs(IQueryCollection query)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var key in UtmKeys)
        {
            var value = query[key].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(value))
                sb.Append($"<input type=\"hidden\" name=\"{key}\" value=\"{WebUtility.HtmlEncode(value)}\" />");
        }
        return sb.ToString();
    }
}

/// <summary>Preference form fields. <c>pref_{permission}</c> fields vary per token and are not listed.</summary>
public sealed class PreferenceUpdateForm
{
    /// <summary><c>unsubscribe_all</c> opts out of every permission; <c>feedback</c> records a survey answer; empty applies the <c>pref_</c> fields.</summary>
    public string? Action { get; set; }

    /// <summary>Survey id from the confirmation page. Used with <c>action=feedback</c>.</summary>
    public Guid? Survey { get; set; }

    /// <summary>Reason id. Used with <c>action=feedback</c>.</summary>
    public Guid? Reason { get; set; }
}

/// <summary>RFC 8058 one-click body.</summary>
public sealed class OneClickForm
{
    [System.Text.Json.Serialization.JsonPropertyName("List-Unsubscribe")]
    [System.ComponentModel.Description("Always `One-Click`.")]
    public string ListUnsubscribe { get; set; } = "One-Click";
}

public sealed class CheckConsentRequest
{
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxBucketLength), System.ComponentModel.DataAnnotations.RegularExpression(InputValidator.NamePattern)]
    public string Bucket { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.EmailAddress, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxEmailLength)]
    public string Email { get; set; } = string.Empty;
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.MaxLength(InputValidator.MaxPermissionLength), System.ComponentModel.DataAnnotations.RegularExpression(InputValidator.NamePattern)]
    public string Permission { get; set; } = string.Empty;
}

public sealed class CheckConsentResponse
{
    /// <summary><c>opted_in</c> or <c>opted_out</c>. A pending double opt-in reports <c>opted_out</c>.</summary>
    [System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.AllowedValues(ConsentStatusWire.OptedIn, ConsentStatusWire.OptedOut)]
    public string Status { get; set; } = string.Empty;

    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

/// <summary>Batch of consent checks.</summary>
public sealed record CheckConsentBatchRequest(
    [property: System.ComponentModel.DataAnnotations.Required, System.ComponentModel.DataAnnotations.Length(1, AdminEndpoints.MaxBatchItems)]
    IReadOnlyList<CheckConsentRequest> Items);

/// <summary>Consent check results in request order.</summary>
public sealed record CheckConsentBatchResponse(IReadOnlyList<CheckConsentBatchResult> Results)
{
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)] public bool Success => true;
}

/// <summary>Status of one email and permission pair.</summary>
public sealed record CheckConsentBatchResult(
    string Bucket,
    string Email,
    string Permission,
    [property: System.ComponentModel.DataAnnotations.AllowedValues(ConsentStatusWire.OptedIn, ConsentStatusWire.OptedOut)]
    string Status);