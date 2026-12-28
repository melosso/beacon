using System.Net;
using System.Net.Sockets;
using Beacon.Core.Models;
using Beacon.Core.Security;
using Beacon.Core.Services;
using Beacon.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Beacon.Tests;

public sealed class EmailPauseTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;
    private readonly SystemConfig _config = new()
    {
        EmailNotifications = true, EmailQueueEnabled = true, EmailProvider = "smtp",
        EmailFromAddress = "beacon@example.com", EmailSmtpHost = "127.0.0.1", EmailSmtpUseTls = false, EmailErrorLimit = 3
    };

    public EmailPauseTests()
    {
        _connection.Open();
        _services = new ServiceCollection()
            .AddLogging()
            .AddDbContext<BeaconDbContext>(o => o.UseSqlite(_connection, Beacon.Storage.StorageConfiguration.SqliteOptions))
            .AddSingleton(new Encryptor("MDEyMzQ1Njc4OTAxMjM0NTY3ODkwMTIzNDU2Nzg5MDE="))
            .AddSingleton<ISystemConfigurationService>(sp => new SystemConfigurationService(sp.GetRequiredService<IServiceScopeFactory>(), _config))
            .AddSingleton<BrandIdentityService>()
            .AddScoped<EmailQueueRepository>()
            .AddScoped(sp => new EmailSenderService(sp.GetRequiredService<Encryptor>(), NullLogger<EmailSenderService>.Instance, sp.GetRequiredService<BrandIdentityService>())
            {
                SendTimeout = TimeSpan.FromSeconds(1)
            })
            .BuildServiceProvider();
        using var scope = _services.CreateScope();
        scope.ServiceProvider.GetRequiredService<BeaconDbContext>().Database.EnsureCreated();
    }

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Each batch uses a new worker: state that survives is state that survives a restart.
    private Task<bool> RunBatchAsync(CancellationToken? ct = null) =>
        new EmailQueueWorker(_services.GetRequiredService<IServiceScopeFactory>(), NullLogger<EmailQueueWorker>.Instance, new EmailDispatchTrigger(), new InstanceOptions())
            .ProcessBatchAsync(ct ?? Ct);

    private async Task<T> QueueAsync<T>(Func<EmailQueueRepository, Task<T>> action)
    {
        using var scope = _services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<EmailQueueRepository>());
    }

    private async Task EnqueueAsync(int count, string? email = null)
    {
        var encryptor = _services.GetRequiredService<Encryptor>();
        for (var i = 0; i < count; i++)
        {
            var token = Guid.NewGuid().ToString("N");
            await QueueAsync(async q =>
            {
                await q.EnqueueAsync(new EmailQueueEntry
                {
                    Bucket = "news", EncryptedEmail = encryptor.Encrypt(email ?? $"user{token}@example.com"), EmailHash = token, Permission = "weekly",
                    ConfirmationToken = token, ConfirmationUrl = $"https://example.com/confirm/{token}", ExpiresAt = DateTime.UtcNow.AddDays(7)
                });
                return true;
            });
        }
    }

    private async Task<List<(EmailQueueStatus Status, int Attempts)>> EntriesAsync()
    {
        using var scope = _services.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<BeaconDbContext>().EmailQueueEntries.AsNoTracking().ToListAsync(Ct);
        return entries.ConvertAll(e => (e.Status, e.AttemptCount));
    }

    private Task<EmailQueueState> StateAsync() => QueueAsync(q => q.GetStateAsync(Ct));

    private void UseUnreachableServer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _config.EmailSmtpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
    }

    private async Task PauseAsync(int emails)
    {
        UseUnreachableServer();
        await EnqueueAsync(emails);
        await RunBatchAsync();
        Assert.NotNull((await StateAsync()).PausedAt);
    }

    private async Task AgeEntriesAsync(int days)
    {
        using var scope = _services.CreateScope();
        var created = DateTime.UtcNow.AddDays(-days);
        await scope.ServiceProvider.GetRequiredService<BeaconDbContext>().EmailQueueEntries.ExecuteUpdateAsync(s => s
            .SetProperty(e => e.CreatedAt, created).SetProperty(e => e.ExpiresAt, created.AddDays(7)), Ct);
    }

    [Fact]
    public async Task Resume_AfterTheLinksExpired_SendsEveryEmailWithAFullLinkLifetime()
    {
        await PauseAsync(5);
        await AgeEntriesAsync(20);
        await RunBatchAsync();
        await using var smtp = new FakeSmtpServer();
        _config.EmailSmtpPort = smtp.Port;

        Assert.True(await QueueAsync(q => q.ResumeAsync(Ct)));
        Assert.False(await QueueAsync(q => q.ResumeAsync(Ct)));
        await RunBatchAsync();

        Assert.Equal(5, smtp.Accepted);
        using var scope = _services.CreateScope();
        var entries = await scope.ServiceProvider.GetRequiredService<BeaconDbContext>().EmailQueueEntries.AsNoTracking().ToListAsync(Ct);
        Assert.All(entries, e => Assert.Equal(e.SentAt!.Value.AddDays(7), e.ExpiresAt));
    }

    [Fact]
    public async Task Resume_WhileTheServerIsStillDown_PausesAgain()
    {
        await PauseAsync(5);
        await QueueAsync(q => q.ResumeAsync(Ct));

        await RunBatchAsync();

        Assert.NotNull((await StateAsync()).PausedAt);
    }

    [Fact]
    public async Task Pause_KeepsUnsentEmailsUntilTheRetentionPeriodEnds()
    {
        await PauseAsync(3);
        await AgeEntriesAsync(91);

        await RunBatchAsync();

        Assert.Empty(await EntriesAsync());
    }

    [Fact]
    public async Task FullBatch_ReportsMoreWork_UntilTheQueueIsEmpty()
    {
        await using var smtp = new FakeSmtpServer();
        _config.EmailSmtpPort = smtp.Port;
        await EnqueueAsync(60);

        Assert.True(await RunBatchAsync());
        Assert.False(await RunBatchAsync());

        Assert.Equal(60, smtp.Accepted);
    }

    [Fact]
    public async Task FullBatch_WithAServerError_WaitsForTheSchedule()
    {
        _config.EmailErrorLimit = 100;
        UseUnreachableServer();
        await EnqueueAsync(50);

        Assert.False(await RunBatchAsync());
    }

    [Fact]
    public async Task ServerErrors_PauseAtTheLimit_AndKeepEveryAttempt()
    {
        UseUnreachableServer();
        await EnqueueAsync(5);

        await RunBatchAsync();

        var state = await StateAsync();
        Assert.Equal((3, true, "Connection failed"), (state.ConsecutiveErrors, state.PausedAt is not null, state.LastError));
        Assert.All(await EntriesAsync(), e => Assert.Equal((EmailQueueStatus.Pending, 0), e));
    }

    [Fact]
    public async Task OneWaitingEmail_CountsOnce_AndIsSentAfterTheOutage()
    {
        UseUnreachableServer();
        await EnqueueAsync(1);
        for (var i = 0; i < 6; i++) await RunBatchAsync();
        Assert.Equal((1, null), ((await StateAsync()).ConsecutiveErrors, (await StateAsync()).PausedAt));
        await using var smtp = new FakeSmtpServer();
        _config.EmailSmtpPort = smtp.Port;

        await RunBatchAsync();

        Assert.Equal([(EmailQueueStatus.Sent, 1)], await EntriesAsync());
        Assert.Equal(1, smtp.Accepted);
    }

    [Fact]
    public async Task SuccessfulSend_ResetsTheCount()
    {
        UseUnreachableServer();
        await EnqueueAsync(2);
        await RunBatchAsync();
        Assert.Equal(2, (await StateAsync()).ConsecutiveErrors);
        await using var smtp = new FakeSmtpServer();
        _config.EmailSmtpPort = smtp.Port;

        await RunBatchAsync();

        var state = await StateAsync();
        Assert.Equal((0, null, null), (state.ConsecutiveErrors, state.PausedAt, state.LastError));
    }

    [Fact]
    public async Task LimitZero_NeverPauses_AndUsesAttempts()
    {
        _config.EmailErrorLimit = 0;
        UseUnreachableServer();
        await EnqueueAsync(5);

        await RunBatchAsync();

        Assert.Null((await StateAsync()).PausedAt);
        Assert.All(await EntriesAsync(), e => Assert.Equal((EmailQueueStatus.Pending, 1), e));
    }

    [Fact]
    public async Task LimitZero_EndsAnEarlierPause()
    {
        await PauseAsync(3);
        _config.EmailErrorLimit = 0;

        await RunBatchAsync();

        Assert.Null((await StateAsync()).PausedAt);
    }

    [Theory]
    [InlineData("MAIL", "530 authentication required", "SMTP 530")]
    [InlineData("MAIL", "421 service not available", "SMTP 421")]
    [InlineData("RCPT", "421 closing channel", "SMTP 421")]
    public async Task RefusedAccountOrService_Counts(string command, string reply, string code)
    {
        await using var smtp = new FakeSmtpServer(command, reply);
        _config.EmailSmtpPort = smtp.Port;
        await EnqueueAsync(1);

        await RunBatchAsync();

        var state = await StateAsync();
        Assert.Equal((1, code), (state.ConsecutiveErrors, state.LastError));
        Assert.Equal([(EmailQueueStatus.Pending, 0)], await EntriesAsync());
    }

    [Theory]
    [InlineData("RCPT", "550 no such user")]
    [InlineData("DATA", "554 message rejected")]
    public async Task RejectedRecipientOrMessage_UsesAnAttempt_AndDoesNotCount(string command, string reply)
    {
        await using var smtp = new FakeSmtpServer(command, reply);
        _config.EmailSmtpPort = smtp.Port;
        await EnqueueAsync(4);

        await RunBatchAsync();

        Assert.Equal(0, (await StateAsync()).ConsecutiveErrors);
        Assert.All(await EntriesAsync(), e => Assert.Equal((EmailQueueStatus.Pending, 1), e));
    }

    // SmtpClient refuses this address before it contacts the server.
    [Fact]
    public async Task AddressTheClientCannotSend_UsesAnAttempt_AndDoesNotCount()
    {
        await using var smtp = new FakeSmtpServer();
        _config.EmailSmtpPort = smtp.Port;
        await EnqueueAsync(4, "ü@example.com");

        await RunBatchAsync();

        Assert.Equal(0, (await StateAsync()).ConsecutiveErrors);
        Assert.All(await EntriesAsync(), e => Assert.Equal((EmailQueueStatus.Pending, 1), e));
    }

    [Fact]
    public async Task SilentServer_TimesOut_AndCounts()
    {
        await using var smtp = new FakeSmtpServer(silent: true);
        _config.EmailSmtpPort = smtp.Port;
        await EnqueueAsync(1);

        await RunBatchAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var state = await StateAsync();
        Assert.Equal((1, "Timeout"), (state.ConsecutiveErrors, state.LastError));
    }

    [Fact]
    public async Task Shutdown_DuringASend_UsesNoAttempt()
    {
        await using var smtp = new FakeSmtpServer(silent: true);
        _config.EmailSmtpPort = smtp.Port;
        await EnqueueAsync(2);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stopping.CancelAfter(200);

        await RunBatchAsync(stopping.Token).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(0, (await StateAsync()).ConsecutiveErrors);
        Assert.All(await EntriesAsync(), e => Assert.Equal((EmailQueueStatus.Pending, 0), e));
    }

    [Fact]
    public async Task SignalNow_WakesTheWorker_InsideTheCooldown()
    {
        var trigger = new EmailDispatchTrigger();
        trigger.Signal();
        await trigger.WaitAsync(Ct);
        trigger.Signal();
        Assert.False(trigger.WaitAsync(Ct).IsCompleted);

        var resumed = new EmailDispatchTrigger();
        resumed.Signal();
        await resumed.WaitAsync(Ct);
        resumed.SignalNow();
        Assert.True(resumed.WaitAsync(Ct).IsCompletedSuccessfully);
    }

    private sealed class FakeSmtpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly string _failCommand;
        private readonly string _failReply;
        private readonly bool _silent;
        private readonly Task _loop;
        private int _accepted;

        public FakeSmtpServer(string command = "", string reply = "", bool silent = false)
        {
            (_failCommand, _failReply, _silent) = (command, reply, silent);
            _listener.Start();
            _loop = Task.Run(AcceptAsync);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Accepted => _accepted;

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    try { await ServeAsync(client); }
                    catch (IOException) { _ = 0; } // The client closed the connection.
                }
            }
            catch (OperationCanceledException) { _ = 0; }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using var reader = new StreamReader(client.GetStream());
            await using var writer = new StreamWriter(client.GetStream()) { NewLine = "\r\n", AutoFlush = true };
            if (!_silent) await writer.WriteLineAsync("220 test");
            while (await reader.ReadLineAsync(_stop.Token) is { } line)
            {
                if (_silent) continue;
                var command = line.Split(' ')[0].ToUpperInvariant();
                if (command == "DATA" && command != _failCommand)
                {
                    await writer.WriteLineAsync("354 go");
                    while (await reader.ReadLineAsync(_stop.Token) is { } body && body != ".") { }
                    Interlocked.Increment(ref _accepted);
                }
                await writer.WriteLineAsync(command == _failCommand ? _failReply : command == "QUIT" ? "221 bye" : "250 ok");
                if (command == "QUIT") return;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _loop;
            _listener.Stop();
            _stop.Dispose();
        }
    }
}
