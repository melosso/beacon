using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Beacon.Tests;

public sealed class StartupTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("beacon-startup-").FullName;

    public StartupTests() =>
        File.Copy(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), Path.Combine(_directory, "appsettings.json"));

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private async Task<(string Output, int? ExitCode)> RunAsync(string environment, string key, string stopAt, Dictionary<string, string>? settings = null)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Beacon.dll")])
        {
            WorkingDirectory = _directory, RedirectStandardOutput = true, UseShellExecute = false
        };
        foreach (var name in new[] { "SIGNING_KEY", "ENCRYPTION_KEY", "PEPPER", "ADMIN_API_KEY" })
            start.Environment[name] = key;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = environment;
        start.Environment["PUBLIC_URL"] = "https://beacon-api.example.com";
        start.Environment["DATABASE_PROVIDER"] = "sqlite";
        start.Environment["CONNECTION_STRING"] = $"Data Source={Path.Combine(_directory, "beacon.db")}";
        start.Environment["API_PORT"] = FreePort();
        start.Environment["ADMIN_PORT"] = FreePort();
        foreach (var (name, value) in settings ?? [])
            start.Environment[name] = value;

        using var process = Process.Start(start)!;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var output = new System.Text.StringBuilder();
        try
        {
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                output.AppendLine(line);
                if (line.Contains(stopAt, StringComparison.Ordinal)) return (output.ToString(), null);
            }
            await process.WaitForExitAsync(timeout.Token);
            return (output.ToString(), process.ExitCode);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    private static string FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port.ToString();
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task PlaceholderKeys_AbortStartup(string environment)
    {
        var (output, exitCode) = await RunAsync(environment, "INSECURE-CHANGE-ME-0123456789-0123456789", stopAt: "Database:");

        Assert.Equal(1, exitCode);
        Assert.All(new[] { "SIGNING_KEY", "ENCRYPTION_KEY", "PEPPER", "ADMIN_API_KEY" }, name => Assert.Contains($"{name} contains the placeholder", output));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("127.0.0.1,::1", false)]
    public async Task TrustedForwardedHeaders_WithoutKnownProxies_Warn(string knownProxies, bool warns)
    {
        var (output, _) = await RunAsync("Production", "0123456789abcdefghijklmnopqrstuvwxyz", stopAt: "Database:",
            new() { ["TRUST_FORWARDED_HEADERS"] = "true", ["KNOWN_PROXIES"] = knownProxies });

        Assert.Contains("Database:", output);
        Assert.Equal(warns, output.Contains("KNOWN_PROXIES is not set", StringComparison.Ordinal));
    }
}
