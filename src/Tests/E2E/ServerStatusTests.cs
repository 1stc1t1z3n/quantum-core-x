using System.Net.Sockets;
using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// The login screen asks each channel for its state like the original client (CServerStateChecker): a plain
/// connection, the 0xCE byte, and it reads <c>int nSize</c> statuses of the 0xD2 answer.
/// </summary>
public sealed class ServerStatusTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task StateCheck_AnswersOneChannelAsTheClientReadsItAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(server.Game, ct);
        var stream = tcp.GetStream();
        await stream.WriteAsync(new byte[] { 0xCE }, ct);

        var port = server.Game.Port;
        byte[] expected = [0xD2, 1, 0, 0, 0, (byte)port, (byte)(port >> 8), (byte)EServerStatus.ONLINE, 1];
        var received = new List<byte>();
        var buffer = new byte[256];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(HeadlessClient.DefaultTimeout);
        while (received.ToArray().AsSpan().IndexOf(expected) < 0)
        {
            var read = await stream.ReadAsync(buffer, timeout.Token); // the handshake comes first
            read.Should().BePositive("the server answers before closing");
            received.AddRange(buffer[..read]);
        }
    }
}
