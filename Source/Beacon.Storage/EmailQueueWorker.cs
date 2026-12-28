using Beacon.Core.Security;
using Beacon.Core.Services;
using Cronos;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Beacon.Storage;

public sealed class EmailQueueWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EmailQueueWorker> _logger;
    private readonly EmailDispatchTrigger _trigger;
    private readonly bool _disabled;

    private const int MaxAttempts = 3;

    public EmailQueueWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<EmailQueueWorker> logger,
        EmailDispatchTrigger trigger,
        InstanceOptions instanceOptions)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _trigger = trigger;
        _disabled = instanceOptions.DisableEmailNotifications;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogDebug("Email queue worker started (notifications disabled at instance level: {Disabled})", _disabled);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // Re-read each tick so toggling the queue in settings takes effect without a restart.
                try { while (IsQueueEnabled() && await ProcessBatchAsync(stoppingToken)) { } }
                catch (Exception ex) { _logger.LogError(ex, "Email queue worker encountered an unhandled error"); }

                var cron = ReadCurrentCron();
                var next = cron.GetNextOccurrence(DateTimeOffset.UtcNow, TimeZoneInfo.Utc);
                if (next is null) break;

                var delay = next.Value - DateTimeOffset.UtcNow;
                if (delay > TimeSpan.Zero)
                {
                    _logger.LogDebug("Email queue worker: next run at {Next} (cron={Cron})", next.Value.UtcDateTime.ToString("o"), cron);
                    await WaitForTriggerOrDelayAsync(delay, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogDebug("Email queue worker stopping due to cancellation");
        }

        _logger.LogDebug("Email queue worker stopped");
    }

    /// <summary>
    /// Waits until either the cron delay elapses or the API signals an early dispatch.
    /// </summary>
    private async Task WaitForTriggerOrDelayAsync(TimeSpan maxDelay, CancellationToken stoppingToken)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        cts.CancelAfter(maxDelay);
        try
        {
            await _trigger.WaitAsync(cts.Token);
            _logger.LogDebug("Email queue worker: woken early by API signal, processing immediately");
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return; // cron interval elapsed; not an app shutdown
        }
    }

    private bool IsQueueEnabled()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            return scope.ServiceProvider.GetRequiredService<ISystemConfigurationService>().Get().EmailQueueEnabled;
        }
        catch (Exception ex)
        {
            // Can't read settings: keep dispatching rather than silently stranding queued mail.
            _logger.LogWarning(ex, "Could not read the email queue setting; processing this batch anyway");
            return true;
        }
    }

    private CronExpression ReadCurrentCron()
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var config = scope.ServiceProvider.GetRequiredService<ISystemConfigurationService>().Get();
            return CronExpression.Parse(config.EmailQueueCron);
        }
        catch
        {
            return CronExpression.Parse("*/5 * * * *");
        }
    }

    private const int BatchSize = 50;

    /// <summary>Sends one batch. Returns true if more emails can be waiting and the server accepts mail.</summary>
    internal async Task<bool> ProcessBatchAsync(CancellationToken stoppingToken)
    {
        if (_disabled)
        {
            _logger.LogDebug("Email queue worker: skipping batch, email notifications disabled at instance level");
            return false;
        }

        using var scope = _scopeFactory.CreateScope();
        var sp = scope.ServiceProvider;

        var config = sp.GetRequiredService<ISystemConfigurationService>().Get();
        var queue   = sp.GetRequiredService<EmailQueueRepository>();
        var now     = DateTime.UtcNow;

        // Purge runs on every cron tick, independent of email-sending configuration.
        var retentionDays = config.EmailQueueRetentionDays > 0 ? config.EmailQueueRetentionDays : 90;
        await queue.PruneExpiredAsync(retentionDays);
        var deleted = await queue.DeleteOldAsync(now.AddDays(-retentionDays));
        if (deleted > 0)
            _logger.LogInformation(
                "Email queue: purged {Count} completed records (retention={Days}d)",
                deleted, retentionDays);

        var providerLower = config.EmailProvider?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!config.EmailNotifications || providerLower is "none" or "")
        {
            _logger.LogDebug(
                "Email queue worker: skipping send, email not configured (enabled={EmailNotifications}, provider={EmailProvider})",
                config.EmailNotifications, config.EmailProvider);
            return false;
        }

        var sender    = sp.GetRequiredService<EmailSenderService>();
        var encryptor = sp.GetRequiredService<Encryptor>();

        var errorLimit = config.EmailErrorLimit;
        if (errorLimit <= 0) await queue.ResumeAsync(stoppingToken);

        var entries = await queue.GetPendingBatchAsync(BatchSize);
        if (entries.Count == 0)
        {
            _logger.LogDebug("Email queue worker: no pending entries");
            return false;
        }

        _logger.LogInformation("Email queue worker: processing batch of {Count} pending entries", entries.Count);

        var serverFailed = false;
        foreach (var entry in entries)
        {
            if (stoppingToken.IsCancellationRequested) return false;
            if (errorLimit > 0 && (await queue.GetStateAsync(stoppingToken)).PausedAt is not null)
            {
                _logger.LogDebug("Email queue worker: sending is paused");
                return false;
            }

            try
            {
                var email = encryptor.Decrypt(entry.EncryptedEmail);
                var sent  = await sender.SendConfirmationAsync(email, entry, config, stoppingToken);

                if (sent)
                {
                    await queue.MarkSentAsync(entry.Id, DateTime.UtcNow);
                    await queue.ResetServerErrorsAsync();
                    _logger.LogInformation("Email queue: confirmation email sent (queue={Id}, bucket={Bucket}, permission={Permission})", entry.Id, entry.Bucket, entry.Permission);
                }
                else
                {
                    _logger.LogWarning("Email queue: provider declined to send, will retry (queue={Id}, bucket={Bucket}, provider={Provider})", entry.Id, entry.Bucket, config.EmailProvider);
                    await queue.MarkFailedAsync(entry.Id, "Sender returned false", NextRetry(entry.AttemptCount));
                }

                // Rate limiting: Resend allows 2 requests per second.
                // We add a 600ms delay between requests to stay safe.
                if (providerLower == "resend")
                {
                    await Task.Delay(600, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return false;
            }
            // The entry keeps its attempts: the recipient is not the cause.
            catch (EmailServerException ex) when (errorLimit > 0)
            {
                serverFailed = true;
                if (await queue.RecordServerErrorAsync(entry.Id, ex.Code, errorLimit))
                    _logger.LogError("Email queue: sending paused after {Limit} consecutive server errors, last error {Code}", errorLimit, ex.Code);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Email queue: failed to send confirmation email (queue={Id}, bucket={Bucket})", entry.Id, entry.Bucket);
                await queue.MarkFailedAsync(entry.Id, ex.Message, NextRetry(entry.AttemptCount));
            }
        }

        _logger.LogDebug("Email queue worker: batch complete");
        return entries.Count == BatchSize && !serverFailed;
    }

    private static DateTime? NextRetry(int attempts) =>
        attempts < MaxAttempts - 1
            ? DateTime.UtcNow.AddMinutes(Math.Pow(2, attempts + 1) * 5)
            : null;
}
