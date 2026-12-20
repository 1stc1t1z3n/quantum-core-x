using System.Net.Sockets;
using AwesomeAssertions;
using QuantumCore;
using QuantumCore.HeadlessClient;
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

    [Fact]
    public async Task AuthConnectionLeftOpen_ClosesAtTheLoginTimeout_AndTheNextLoginWorksAsync()
    {
        // S1-85: the auth sends no Ping. A client left at the login screen (after a wrong password its connection
        // stays open) is closed at the login timeout, and the next "Login" opens a new connection that works.
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer
        {
            Hosting = (mode, opts) =>
            {
                // the bot below logs in within it, hashing the password: 3 s were too few with the whole E2E suite
                // running in parallel (its connection was closed halfway)
                if (mode == HostingOptions.MODE_AUTH) opts.LoginTimeout = TimeSpan.FromSeconds(10);
            }
        };
        await server.InitializeAsync();
        await server.CreateAccountAsync("ecralogin");
        using var client = new TcpClient();
        await client.ConnectAsync(server.Auth, ct);

        await DrainUntilClosedAsync(client.GetStream(), ct).WaitAsync(TimeSpan.FromSeconds(30), ct);
        server.Logs.Should().Contain(m => m.Contains("not logged in after"));

        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "ecralogin",
            TestServer.Password, cancellationToken: ct);
        bot.Characters.Should().NotBeNull();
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
