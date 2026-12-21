using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using QuantumCore;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;
using Xunit;
using Ping = QuantumCore.API.Packets.Ping;
using Pong = QuantumCore.API.Packets.Pong;

namespace Core.Tests;

/// <summary>S1-50 (SEC-06): a connection that stops sending, or never logs in, closes</summary>
public class ConnectionTimeoutTests
{
    private static readonly TimeSpan IdleTimeout = new HostingOptions().IdleTimeout;

    [Fact]
    public async Task Silent_ClosesAfterTheIdleTimeoutAsync()
    {
        // the read waited for the next byte forever: a client that connects and sends nothing kept the socket
        await using var test = await TimedConnection.StartAsync(loggedIn: true);

        test.Time.Advance(IdleTimeout - TimeSpan.FromSeconds(1));
        test.Connection.Closing.IsCompleted.Should().BeFalse();

        test.Time.Advance(TimeSpan.FromSeconds(1));
        test.Connection.Closing.IsCompleted.Should().BeTrue();
        test.Connection.Closes.Should().Be(1, "it closes through Close, which saves the player");
    }

    [Fact]
    public async Task AnsweringThePingForTenMinutes_StaysConnectedAsync()
    {
        // a bot standing still sends nothing but the Pong to the Ping of every 5 s
        await using var test = await TimedConnection.StartAsync(loggedIn: true);

        for (var elapsed = TimeSpan.Zero; elapsed < TimeSpan.FromMinutes(10); elapsed += TimeSpan.FromSeconds(5))
        {
            test.Time.Advance(TimeSpan.FromSeconds(5));
            await test.ReceiveAsync(new Pong());
        }

        test.Connection.Closing.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task SendingButNeverAnsweringThePing_ClosesAtThePongTimeoutAsync()
    {
        // S1-138: it sends a packet every 5 s, so the idle timeout never fires, and no Pong
        await using var test = await TimedConnection.StartAsync(loggedIn: true);
        var pongTimeout = new HostingOptions().PongTimeout;

        for (var elapsed = TimeSpan.Zero; elapsed < pongTimeout - TimeSpan.FromSeconds(5);
             elapsed += TimeSpan.FromSeconds(5))
        {
            test.Time.Advance(TimeSpan.FromSeconds(5));
            await test.ReceiveAsync(new Ping());
        }

        test.Connection.Closing.IsCompleted.Should().BeFalse();
        for (var i = 0; i < 3; i++)
        {
            test.Time.Advance(TimeSpan.FromSeconds(5));
            await test.ReceiveAsync(new Ping());
        }

        test.Connection.Closing.IsCompleted.Should().BeTrue("it closes through Close, which saves the player");
        test.Connection.Closes.Should().Be(1);
    }

    [Fact]
    public async Task StoppedServer_DoesNotCountAgainstTheClientAsync()
    {
        // a check that runs late (the process was stopped) restarts the count
        await using var test = await TimedConnection.StartAsync(loggedIn: true);
        for (var i = 0; i < 11; i++)
        {
            test.Time.Advance(TimeSpan.FromSeconds(5));
            await test.ReceiveAsync(new Ping());
        }

        test.Time.Advance(TimeSpan.FromSeconds(20));
        test.Connection.Closing.IsCompleted.Should().BeFalse();
        for (var i = 0; i < 12; i++)
        {
            test.Time.Advance(TimeSpan.FromSeconds(5));
            await test.ReceiveAsync(new Ping());
        }

        test.Connection.Closing.IsCompleted.Should().BeTrue();
    }

    [Fact]
    public async Task SendingButNeverLoggingIn_ClosesAfterTheLoginTimeoutAsync()
    {
        // the handshake and the Pong are accepted before the login: they alone kept the connection open
        await using var test = await TimedConnection.StartAsync(loggedIn: false);

        for (var i = 0; i < 5; i++)
        {
            test.Time.Advance(TimeSpan.FromSeconds(5));
            await test.ReceiveAsync(new Pong());
        }

        test.Connection.Closing.IsCompleted.Should().BeFalse();
        test.Time.Advance(new HostingOptions().LoginTimeout - TimeSpan.FromSeconds(25));
        test.Connection.Closing.IsCompleted.Should().BeTrue();
    }

    private sealed class TimedConnection : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TcpClient _client = new();
        private readonly Channel<object> _packets = Channel.CreateUnbounded<object>();

        public FakeTimeProvider Time { get; } = new();
        public TestConnection Connection { get; }

        private TimedConnection(bool loggedIn)
        {
            Connection = new TestConnection(new ServerClock(Time), _packets.Reader) { Authenticated = loggedIn };
        }

        public static async Task<TimedConnection> StartAsync(bool loggedIn)
        {
            var ct = TestContext.Current.CancellationToken;
            var test = new TimedConnection(loggedIn);
            test._listener.Start();
            await test._client.ConnectAsync((IPEndPoint)test._listener.LocalEndpoint, ct);
            test.Connection.Init(await test._listener.AcceptTcpClientAsync(ct));
            await test.Connection.StartAsync(ct);
            // ExecuteAsync runs on its own: the handshake it sends comes after it armed the timeouts
            await test._client.GetStream().ReadExactlyAsync(new byte[1], ct);
            return test;
        }

        /// <summary>Returns once the connection has handled the packet (and so re-armed its timeout)</summary>
        public async Task ReceiveAsync(object packet)
        {
            await _packets.Writer.WriteAsync(packet, TestContext.Current.CancellationToken);
            // a closed connection handles nothing more (S2-01)
            for (var i = 0; i < 100 && !Connection.IsClosed; i++)
            {
                if (await Connection.Received.WaitAsync(TimeSpan.FromMilliseconds(100),
                        TestContext.Current.CancellationToken)) return;
            }

            if (!Connection.IsClosed) throw new TimeoutException("The packet was not handled and the connection is open");
        }

        public async ValueTask DisposeAsync()
        {
            await Connection.StopAsync(CancellationToken.None);
            Connection.Dispose();
            _client.Dispose();
            _listener.Dispose();
        }
    }

    private sealed class TestConnection(ServerClock clock, ChannelReader<object> packets)
        : Connection(NullLogger.Instance, new ChannelPacketReader(packets), new HostingOptions())
    {
        private int _closes;

        public bool Authenticated { get; init; }
        public int Closes => _closes;
        public SemaphoreSlim Received { get; } = new(0);

        protected override bool LoggedIn => Authenticated;

        protected override bool IsPong(object packet) => packet is Pong;

        protected override void OnHandshakeFinished()
        {
        }

        protected override Task OnCloseAsync(bool expected = true)
        {
            Interlocked.Increment(ref _closes);
            return Task.CompletedTask;
        }

        protected override Task OnReceiveAsync(IPacketSerializable packet)
        {
            Received.Release();
            return Task.CompletedTask;
        }

        protected override ServerClock GetClock() => clock;
    }

    private sealed class ChannelPacketReader(ChannelReader<object> packets) : IPacketReader
    {
        public IAsyncEnumerable<object> EnumerateAsync(Stream stream, CancellationToken token = default) =>
            packets.ReadAllAsync(token);
    }
}
