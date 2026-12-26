using System.Collections.Concurrent;
using System.Net;

namespace Beacon.Security;

public sealed class SubmissionRateLimiter(TimeProvider? timeProvider = null)
{
    private static readonly TimeSpan WindowLength = TimeSpan.FromMinutes(1);
    private readonly ConcurrentDictionary<string, Window> _windows = new();
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    internal int TrackedClients => _windows.Count;

    public bool IsRateLimited(Guid formId, string clientIp, int maxRequestsPerMinute)
    {
        var now = _time.GetUtcNow();
        var window = _windows.AddOrUpdate(
            $"{formId}:{clientIp}",
            _ => new Window(now, 1),
            (_, existing) => now - existing.Start >= WindowLength ? new Window(now, 1) : existing with { Count = existing.Count + 1 });

        // Cleanup old keys periodically
        if (Random.Shared.Next(100) == 0)
            RemoveExpired(now);

        return window.Count > maxRequestsPerMinute;
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var entry in _windows)
            if (now - entry.Value.Start >= WindowLength)
                _windows.TryRemove(entry);
    }

    public static string GetClientIp(HttpContext context) => ClientKey(context.Connection.RemoteIpAddress);

    /// <summary>Rate limit key of an address: the IPv4 address, or the /64 network of an IPv6 address.</summary>
    internal static string ClientKey(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) return address.MapToIPv4().ToString();
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6) return address.ToString();
        return new IPAddress([.. address.GetAddressBytes()[..8], .. new byte[8]]) + "/64";
    }

    private readonly record struct Window(DateTimeOffset Start, int Count);
}
