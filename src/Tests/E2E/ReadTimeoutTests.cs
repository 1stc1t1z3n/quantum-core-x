using System.Net.Sockets;
using AwesomeAssertions;
using QuantumCore;
using Xunit;

namespace E2E;

/// <summary>
/// S1-50 (SEC-06 of docs/qa/matriz-seguranca-e2e.md): a packet that announces more bytes than it sends no longer
/// holds the connection; the server closes it after the idle timeout.
/// </summary>
public sealed class ReadTimeoutTests
{
    [Fact]
    public async Task Sec06_HeaderWithoutTheRest_ClosesAfterTheIdleTimeoutAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer { Hosting = (_, opts) => opts.IdleTimeout = TimeSpan.FromSeconds(1) };
        await server.InitializeAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(server.Game, ct);
        var stream = client.GetStream();

        // a handshake (0xFF) has 12 bytes after the header: send 2 and wait
        await stream.WriteAsync(new byte[] { 0xFF, 0x01, 0x02 }, ct);

        await DrainUntilClosedAsync(stream, ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        server.Logs.Should().Contain(m => m.Contains("no packet for"));
    }

    [Fact]
    public async Task Sec06_AuthConnectionSilent_ClosesAfterTheAuthIdleTimeoutAsync()
    {
        // the auth connection read the game's options: a process with the auth alone ignored its own timeouts
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer
        {
            Hosting = (mode, opts) =>
            {
                if (mode == HostingOptions.MODE_AUTH) opts.IdleTimeout = TimeSpan.FromSeconds(1);
            }
        };
        await server.InitializeAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(server.Auth, ct);

        await DrainUntilClosedAsync(client.GetStream(), ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    /// <summary>Reads what the server sends (its handshake) until it closes the connection</summary>
    private static async Task DrainUntilClosedAsync(NetworkStream stream, CancellationToken ct)
    {
        var buffer = new byte[256];
        try
        {
            while (await stream.ReadAsync(buffer, ct) > 0)
            {
            }
        }
        catch (IOException)
        {
            // a reset closes it too
        }
    }
}
