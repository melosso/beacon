using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Beacon.Core.Models;
using Beacon.Core.Security;
using Serilog;

namespace Beacon.Core.Services;

public sealed class WebhookService : IWebhookService
{
    private static readonly ILogger Logger = Log.ForContext<WebhookService>();
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private readonly IWebhookRepository _repository;
    private readonly Encryptor _encryptor;
    private readonly WebhookDeliveryQueue _deliveryQueue;
    private readonly ISystemConfigurationService? _config;
    private readonly IConsentRepository? _consents;

    public WebhookService(
        IWebhookRepository repository,
        Encryptor encryptor,
        WebhookDeliveryQueue deliveryQueue,
        ISystemConfigurationService? config = null,
        IConsentRepository? consents = null)
    {
        _repository = repository;
        _encryptor = encryptor;
        _deliveryQueue = deliveryQueue;
        _config = config;
        _consents = consents;
    }

    public async Task<WebhookConfig?> GetWebhookConfigAsync(string bucket) =>
        Decrypt(await _repository.GetByBucketAsync(bucket));

    public async Task<IReadOnlyList<WebhookConfig>> GetWebhookConfigsAsync() =>
        (await _repository.GetAllAsync()).Select(Decrypt).OfType<WebhookConfig>().OrderBy(c => c.Bucket).ToList();

    public async Task<bool> SetWebhookEnabledAsync(string bucket, bool enabled)
    {
        var config = await _repository.GetByBucketAsync(bucket.Trim().ToLowerInvariant());
        if (config is null)
        {
            return false;
        }

        config.IsEnabled = enabled;
        await _repository.UpsertAsync(config);
        return true;
    }

    private WebhookConfig? Decrypt(WebhookConfig? config)
    {
        if (config == null)
        {
            return null;
        }

        var bucket = config.Bucket;
        try
        {
            var decryptedConfig = new WebhookConfig
            {
                Id = config.Id,
                Bucket = config.Bucket,
                EncryptedUrl = _encryptor.Decrypt(config.EncryptedUrl),
                EncryptedMethod = _encryptor.Decrypt(config.EncryptedMethod),
                EncryptedHeaders = config.EncryptedHeaders != null
                    ? _encryptor.Decrypt(config.EncryptedHeaders)
                    : null,
                EncryptedSecret = null, // Never return the secret after initial creation
                BodyTemplate = config.BodyTemplate,
                IsEnabled = config.IsEnabled,
                BucketEvents = config.BucketEvents,
                CreatedAt = config.CreatedAt,
                LastTriggeredAt = config.LastTriggeredAt,
                TriggerCount = config.TriggerCount
            };
            return decryptedConfig;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to decrypt webhook config for bucket {Bucket}", bucket);
            return null;
        }
    }

    public async Task<string?> SaveWebhookConfigAsync(
        string bucket,
        string url,
        string method,
        Dictionary<string, string>? headers,
        string? bodyTemplate,
        bool bucketEvents = false)
    {
        var normalizedBucket = bucket.Trim().ToLowerInvariant();

        var existing = await _repository.GetByBucketAsync(normalizedBucket);
        string? secret = existing is null
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            : null;

        var config = new WebhookConfig
        {
            Id = Guid.NewGuid(),
            Bucket = normalizedBucket,
            EncryptedUrl = _encryptor.Encrypt(url),
            EncryptedMethod = _encryptor.Encrypt(method.ToUpperInvariant()),
            EncryptedHeaders = headers != null && headers.Count > 0
                ? _encryptor.Encrypt(JsonSerializer.Serialize(headers))
                : null,
            EncryptedSecret = secret is null ? null : _encryptor.Encrypt(secret),
            BodyTemplate = bodyTemplate,
            IsEnabled = existing?.IsEnabled ?? true,
            BucketEvents = bucketEvents
        };

        await _repository.UpsertAsync(config);

        return secret;
    }

    public async Task<string?> RotateWebhookSecretAsync(string bucket)
    {
        var config = await _repository.GetByBucketAsync(bucket.Trim().ToLowerInvariant());
        if (config is null)
        {
            return null;
        }

        var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        config.EncryptedSecret = _encryptor.Encrypt(secret);
        await _repository.UpsertAsync(config);
        return secret;
    }

    public async Task DeleteWebhookConfigAsync(string bucket)
    {
        var normalizedBucket = bucket.Trim().ToLowerInvariant();
        await _repository.DeleteByBucketAsync(normalizedBucket);
    }

    public async Task TriggerWebhookAsync(string bucket, WebhookTriggerData data)
    {
        if (_config?.Get().WebhooksEnabled == false)
        {
            return;
        }

        var config = await _repository.GetByBucketAsync(bucket);
        if (config is { IsEnabled: true })
        {
            // Payloads report the effective status: a suppressed email reads as opted out in every bucket.
            if (_consents is not null && (await _consents.GetSuppressedAsync([data.EmailHash])).Count > 0)
                data.Permissions = data.Permissions.ConvertAll(p => new PermissionState { Permission = p.Permission, Status = ConsentStatus.OptedOut });
            await EnqueueAsync(config, bucket, SubstituteVariables(config.BodyTemplate, data));
        }
    }

    public async Task TriggerBucketEventAsync(BucketChangedEvent bucketEvent)
    {
        if (_config?.Get().WebhooksEnabled == false)
        {
            return;
        }

        var config = await _repository.GetByBucketAsync(bucketEvent.Bucket);
        if (config is { IsEnabled: true, BucketEvents: true })
        {
            await EnqueueAsync(config, bucketEvent.Bucket, JsonSerializer.Serialize(bucketEvent, WebJson));
        }
    }

    private async Task EnqueueAsync(WebhookConfig config, string bucket, string? body)
    {
        try
        {
            var pending = new PendingWebhook
            {
                Id = Guid.NewGuid(),
                Bucket = bucket,
                EncryptedBody = body is null ? null : _encryptor.Encrypt(body),
                WebhookId = $"msg_{Guid.NewGuid():N}",
                CreatedAt = DateTime.UtcNow
            };
            await _repository.AddPendingAsync(pending);
            await _deliveryQueue.EnqueueAsync(BuildMessage(config, pending, body));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to enqueue webhook for bucket {Bucket}", bucket);
        }
    }

    public async Task ReplayPendingAsync(DateTime createdBefore)
    {
        foreach (var pending in await _repository.GetPendingAsync(createdBefore))
        {
            try
            {
                var config = await _repository.GetByBucketAsync(pending.Bucket);
                if (config is not { IsEnabled: true } || _config?.Get().WebhooksEnabled == false)
                {
                    await _repository.DeletePendingAsync(pending.Id);
                    continue;
                }
                var body = pending.EncryptedBody is null ? null : _encryptor.Decrypt(pending.EncryptedBody);
                await _deliveryQueue.EnqueueAsync(BuildMessage(config, pending, body));
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to replay webhook for bucket {Bucket}", pending.Bucket);
                await _repository.DeletePendingAsync(pending.Id);
            }
        }
    }

    // Signs with a fresh timestamp: receivers reject stale webhook-timestamp values.
    private WebhookDeliveryMessage BuildMessage(WebhookConfig config, PendingWebhook pending, string? body)
    {
        var url = _encryptor.Decrypt(config.EncryptedUrl);
        var method = _encryptor.Decrypt(config.EncryptedMethod);

        Dictionary<string, string>? headers = null;
        if (!string.IsNullOrEmpty(config.EncryptedHeaders))
        {
            var headersJson = _encryptor.Decrypt(config.EncryptedHeaders);
            headers = JsonSerializer.Deserialize<Dictionary<string, string>>(headersJson);
        }

        var webhookId = pending.WebhookId;
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string? signature = null;
        string? standardSignature = null;
        if (!string.IsNullOrEmpty(config.EncryptedSecret) && !string.IsNullOrEmpty(body))
        {
            var secret = _encryptor.Decrypt(config.EncryptedSecret);
            signature = ComputeSignature(body, secret);
            standardSignature = ComputeStandardSignature(webhookId, timestamp, body, secret);
        }

        return new WebhookDeliveryMessage
        {
            PendingId = pending.Id,
            WebhookConfigId = config.Id,
            Url = url,
            Method = method,
            Headers = headers,
            Body = body,
            SignatureHeader = signature,
            WebhookId = webhookId,
            Timestamp = timestamp,
            StandardSignature = standardSignature,
            Bucket = pending.Bucket
        };
    }

    public async Task<IReadOnlyList<string>> GetWebhookBucketsAsync()
    {
        var configs = await _repository.GetAllAsync();
        return configs
            .Where(c => c.IsEnabled)
            .Select(c => c.Bucket)
            .ToList();
    }

    private static string ComputeSignature(string payload, string secret)
    {
        var keyBytes = Convert.FromBase64String(secret);
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        var hash = HMACSHA256.HashData(keyBytes, payloadBytes);
        return $"sha256={Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    // Standard Webhooks: receivers verify with the secret prefixed by "whsec_" and reject stale timestamps.
    internal static string ComputeStandardSignature(string webhookId, long timestamp, string body, string secret)
    {
        var hash = HMACSHA256.HashData(Convert.FromBase64String(secret), Encoding.UTF8.GetBytes($"{webhookId}.{timestamp}.{body}"));
        return $"v1,{Convert.ToBase64String(hash)}";
    }

    internal static string? SubstituteVariables(string? template, WebhookTriggerData data)
    {
        if (string.IsNullOrEmpty(template))
        {
            return template;
        }

        var result = template;
        result = Regex.Replace(result, @"\{\{bucket\}\}", _ => JsonEscape(data.Bucket), RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\{\{email\}\}", _ => JsonEscape(data.Email), RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\{\{emailHash\}\}", _ => JsonEscape(data.EmailHash), RegexOptions.IgnoreCase);
        result = Regex.Replace(result, @"\{\{timestamp\}\}", _ => JsonEscape(data.Timestamp.ToString("O")), RegexOptions.IgnoreCase);

        // {{permissions}} outputs the raw JSON array of all permission states
        var permissionsJson = JsonSerializer.Serialize(data.Permissions.Select(p => new
        {
            permission = p.Permission,
            status = p.Status.ToString()
        }));
        result = Regex.Replace(result, @"\{\{permissions\}\}", _ => permissionsJson, RegexOptions.IgnoreCase);
        // Backwards compat alias
        result = Regex.Replace(result, @"\{\{changes\}\}", _ => permissionsJson, RegexOptions.IgnoreCase);

        if (!string.IsNullOrEmpty(data.CustomFields))
        {
            result = Regex.Replace(result, @"\{\{customFields\}\}", _ => JsonEscape(data.CustomFields), RegexOptions.IgnoreCase);
        }

        return result;
    }

    private static string JsonEscape(string value)
    {
        // Serialize produces "\"escaped\"", strip the surrounding quotes
        var serialized = JsonSerializer.Serialize(value);
        return serialized[1..^1];
    }
}
