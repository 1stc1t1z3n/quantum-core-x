using System.Net;
using System.Net.Sockets;
using AwesomeAssertions;
using Xunit;

namespace E2E;

/// <summary>
/// S1-84: at most <c>MaxConnectionsPerIp</c> connections from one IP, counted apart by the auth and the game server.
/// One more is closed on accept; a connection that ends, however it ends, gives its slot back.
/// </summary>
public sealed class ConnectionLimitTests
{
    private const int Limit = 5;

    [Fact]
    public async Task SixthFromOneIp_IsRefused_OnAuthAndGameApart_AndAClosedOneGivesItsSlotBackAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer { Hosting = (_, opts) => opts.MaxConnectionsPerIp = Limit };
        await server.InitializeAsync();
        var open = new List<TcpClient>();
        try
        {
            foreach (var endPoint in new[] { server.Auth, server.Game })
            {
                for (var i = 0; i < Limit; i++)
                {
                    var client = await ConnectAsync(endPoint, ct);
                    open.Add(client);
                    (await IsServedAsync(client, ct)).Should().BeTrue($"connection {i + 1} of {Limit}");
                }

                using var sixth = await ConnectAsync(endPoint, ct);
                (await IsServedAsync(sixth, ct)).Should().BeFalse("the sixth from one IP");
            }

            server.Logs.Should().Contain(m => m.Contains("over the limit per IP"));

            // closed by the client, and reset (the server's read fails): each gives its slot back
            open[0].Dispose();
            (await ServedSoonAsync(server.Auth, open, ct)).Should().BeTrue("after a close");
            open[Limit].Client.LingerState = new LingerOption(true, 0);
            open[Limit].Dispose();
            (await ServedSoonAsync(server.Game, open, ct)).Should().BeTrue("after a reset");
        }
        finally
        {
            foreach (var client in open) client.Dispose();
        }
    }

    private static async Task<TcpClient> ConnectAsync(IPEndPoint endPoint, CancellationToken ct)
    {
        var client = new TcpClient();
        await client.ConnectAsync(endPoint, ct);
        return client;
    }

    /// <summary>True when the server starts the handshake; false when it closes the connection instead</summary>
    private static async Task<bool> IsServedAsync(TcpClient client, CancellationToken ct)
    {
        var buffer = new byte[64];
        try
        {
            return await client.GetStream().ReadAsync(buffer, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct) > 0;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>The slot comes back when the server has seen the close: retry for a few seconds</summary>
    private static async Task<bool> ServedSoonAsync(IPEndPoint endPoint, List<TcpClient> open, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var client = await ConnectAsync(endPoint, ct);
            if (await IsServedAsync(client, ct))
            {
                open.Add(client);
                return true;
            }

            client.Dispose();
            await Task.Delay(100, ct);
        }

        return false;
    }
}
