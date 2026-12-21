using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using QuantumCore;
using QuantumCore.API.Core.Timekeeping;
using Attack = QuantumCore.API.Packets.Attack;
using ChatIncoming = QuantumCore.API.Packets.ChatIncoming;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;
using Pong = QuantumCore.API.Packets.Pong;
using Xunit;

namespace Core.Tests;

/// <summary>S2-35: packets per second per connection, overall and by header, before any handler</summary>
public class PacketRateLimiterTests
{
    private const byte AttackHeader = 0x02, GuildHeader = 0x50;
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static PacketLimitOptions Options(int perSecond = 0, int closeAt = 0, int perHeader = 0,
        params (string Key, int Limit)[] headers)
    {
        var options = new PacketLimitOptions
        {
            PerSecond = perSecond, CloseAtPerSecond = closeAt, PerHeaderPerSecond = perHeader, Headers = []
        };
        foreach (var (key, limit) in headers) options.Headers[key] = limit;
        return options;
    }

    private static int Accepted(PacketRateLimiter limiter, byte? header, int count) =>
        Enumerable.Range(0, count).Count(_ => limiter.Check(header) == PacketVerdict.Accept);

    [Fact]
    public void OverTheLimitOfTheConnection_TheRestOfTheSecondIsDropped_ThenAcceptedAgain()
    {
        var time = new FakeTimeProvider();
        var limiter = new PacketRateLimiter(Options(perSecond: 10), time);

        Accepted(limiter, AttackHeader, 10).Should().Be(10);
        limiter.Check(GuildHeader).Should().Be(PacketVerdict.Drop, "any header counts in the limit of the connection");
        limiter.Check(null).Should().Be(PacketVerdict.Drop);
        limiter.DroppedInWindow.Should().Be(2);

        time.Advance(Second - TimeSpan.FromTicks(1));
        limiter.Check(AttackHeader).Should().Be(PacketVerdict.Drop, "still the same second");
        time.Advance(TimeSpan.FromTicks(1));
        Accepted(limiter, AttackHeader, 11).Should().Be(10);
    }

    [Fact]
    public void OverTheLimitOfAHeader_OnlyThatHeaderIsDropped()
    {
        var time = new FakeTimeProvider();
        var limiter = new PacketRateLimiter(Options(perHeader: 5, headers: ("0x02", 20)), time);

        Accepted(limiter, GuildHeader, 8).Should().Be(5, "the default limit of a header");
        Accepted(limiter, AttackHeader, 25).Should().Be(20, "its own limit");
        Accepted(limiter, 0x03, 5).Should().Be(5, "another header has its own count");
        Accepted(limiter, null, 50).Should().Be(50, "an unknown header has only the limits of the connection");

        time.Advance(Second);
        Accepted(limiter, GuildHeader, 5).Should().Be(5);
    }

    [Fact]
    public void OverTheCloseLimit_DroppedOnesIncluded_TheConnectionCloses()
    {
        var limiter = new PacketRateLimiter(Options(perSecond: 10, closeAt: 30), new FakeTimeProvider());

        Enumerable.Range(0, 30).Select(_ => limiter.Check(AttackHeader)).Should().NotContain(PacketVerdict.Close);
        limiter.Check(AttackHeader).Should().Be(PacketVerdict.Close);
    }

    [Fact]
    public void Zero_IsNoLimit()
    {
        var limiter = new PacketRateLimiter(Options(headers: ("0x02", 0)), new FakeTimeProvider());

        Accepted(limiter, AttackHeader, 10_000).Should().Be(10_000);
    }

    [Fact]
    public void Defaults_GiveTheBurstsOfAPlayerMoreAndTheDatabaseWorkLess()
    {
        var options = new PacketLimitOptions();
        var limits = options.HeaderLimits();

        options.Enabled.Should().BeTrue();
        options.PerSecond.Should().BeLessThan(options.CloseAtPerSecond);
        limits[AttackHeader].Should().BeGreaterThan(options.PerHeaderPerSecond);
        limits[GuildHeader].Should().BeLessThan(options.PerHeaderPerSecond);
        limits[0xFE].Should().Be(options.PerHeaderPerSecond, "Pong is not in the list");
    }

    [Fact]
    public void HeaderKeys_InHexOrDecimal_FromTheConfiguration_ReplaceTheDefaults()
    {
        var options = new PacketLimitOptions();
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["PacketLimits:Headers:0x02"] = "7", ["PacketLimits:Headers:0x0b"] = "8",
                ["PacketLimits:Headers:254"] = "9", ["PacketLimits:PerHeaderPerSecond"] = "3"
            })
            .Build().GetSection("PacketLimits").Bind(options);

        var limits = options.HeaderLimits();

        limits[AttackHeader].Should().Be(7);
        limits[0x0B].Should().Be(8, "a key is not case sensitive");
        limits[0xFE].Should().Be(9);
        limits[0x01].Should().Be(3);
        limits[GuildHeader].Should().Be(10, "a default not configured stays");
    }

    [Theory]
    [InlineData("0x100")]
    [InlineData("256")]
    [InlineData("attack")]
    [InlineData("-1")]
    public void HeaderKey_ThatIsNotAByte_Throws(string key)
    {
        var options = Options(headers: (key, 5));

        var limits = () => options.HeaderLimits();

        limits.Should().Throw<FormatException>().WithMessage($"*\"{key}\"*");
    }

    [Fact]
    public void Check_AndTheHeaderOfAPacket_AllocateNothing()
    {
        var time = new FakeTimeProvider();
        var limiter = new PacketRateLimiter(new PacketLimitOptions(), time);
        var reader = NetworkingTests.GetReader();
        object packet = new Attack();
        CheckAll(limiter, reader, packet); // JIT

        long allocated = 0;
        for (var second = 0; second < 5; second++)
        {
            time.Advance(Second); // a new window: the counters are cleared, not allocated
            var before = GC.GetAllocatedBytesForCurrentThread();
            CheckAll(limiter, reader, packet);
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        }

        allocated.Should().Be(0);
    }

    private static void CheckAll(PacketRateLimiter limiter, IPacketReader reader, object packet)
    {
        for (var i = 0; i < 400; i++) // accepted, dropped by the header, dropped by the connection
        {
            byte? header = reader.TryGetHeader(packet, out var h) ? h : null;
            limiter.Check(header);
        }
    }

    [Fact]
    public void TheHeaderOfAPacket_ComesFromTheReader()
    {
        var reader = NetworkingTests.GetReader();

        reader.TryGetHeader(new Attack(), out var attack).Should().BeTrue();
        attack.Should().Be(AttackHeader);
        reader.TryGetHeader(new ChatIncoming(), out var chat).Should().BeTrue();
        chat.Should().Be(0x03);
        reader.TryGetHeader(new Pong(), out _).Should().BeFalse("not one of this reader's packets");
        reader.TryGetHeader("not a packet", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Connection_DropsBeforeTheHandler_AndClosesOverTheCloseLimitAsync()
    {
        var options = new HostingOptions
        {
            PacketLimits = Options(perSecond: 1000, closeAt: 40, perHeader: 10)
        };
        await using var test = await LimitedConnection.StartAsync(options);

        for (var i = 0; i < 15; i++) await test.SendAsync(new Pong());
        await test.SendAsync(new Attack()); // another header: handled, and after the 15 Pongs

        await TestServerWait.UntilAsync(() => test.Connection.Handled == 11, "the Attack handled");
        test.Connection.Handled.Should().Be(11, "10 Pongs and the Attack; 5 Pongs dropped");
        test.Connection.Dropped.Should().Equal(Enumerable.Repeat<byte?>(0xFE, 5));

        // 16 in this second so far: the 41st closes the connection, and nothing after it is handled
        for (var i = 0; i < 30; i++) await test.SendAsync(new Attack());
        await test.Connection.Closing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        test.Connection.Handled.Should().Be(11 + 9, "the Attack limit is 10 a second");
    }

    // S2-01: a client that floods is not waited for. The server gives back its place in MaxConnectionsPerIp when the
    // ExecuteTask ends, so its socket must be gone by then, and not after the 5 s its last packets may take
    [Theory]
    [InlineData(false)]
    [InlineData(true)] // the last packets are leaving: its second Close does nothing
    public async Task Connection_OverTheCloseLimit_ItsSocketClosesAtOnceAsync(bool closing)
    {
        await using var test = await LimitedConnection.StartAsync(LastPacketsOptions());
        test.QueueMoreThanTheSocketTakes();
        if (closing) test.Connection.Close();
        for (var i = 0; i < 40; i++) await test.SendAsync(new Pong());
        await TestServerWait.UntilAsync(() => test.Connection.Dropped.Count == (closing ? 0 : 30) && test.Unread == 0,
            "the packets under the limit read");
        await test.WriterWaitsAsync();

        await test.SendAsync(new Pong());
        await AssertTheSocketClosesWithTheReadLoopAsync(test);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Connection_HalfClosedByAClientThatDoesNotRead_ItsSocketClosesAtOnceAsync(bool closing)
    {
        // the end of what it sends ends the reading too: its place in MaxConnectionsPerIp came back, the socket stayed
        await using var test = await LimitedConnection.StartAsync(LastPacketsOptions());
        test.QueueMoreThanTheSocketTakes();
        if (closing) test.Connection.Close();
        await test.WriterWaitsAsync();

        test.ShutdownSend();
        await AssertTheSocketClosesWithTheReadLoopAsync(test);
    }

    private static async Task AssertTheSocketClosesWithTheReadLoopAsync(LimitedConnection test)
    {
        await test.Connection.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        test.Socket.SafeHandle.IsClosed.Should().BeTrue();
        await TestServerWait.UntilAsync(
            () => test.Connection.Log.Entries.Any(x => x.Message.EndsWith("was closed while sending", StringComparison.Ordinal)),
            "the writer ended");
        test.Connection.Log.Entries.Should().NotContain(x => x.Level >= LogLevel.Error);
        test.Connection.OnCloses.Should().Be(1);
    }

    [Fact]
    public async Task Connection_Closing_UnderTheCloseLimit_ItsLastPacketsArriveAsync()
    {
        // S2-01: what comes while the last packets leave is read past, not handled
        await using var test = await LimitedConnection.StartAsync(LastPacketsOptions());
        var last = test.QueueMoreThanTheSocketTakes();
        test.Connection.Close();

        for (var i = 0; i < 40; i++) await test.SendAsync(new Pong());
        await TestServerWait.UntilAsync(() => test.Unread == 0, "the packets read");

        (await test.ReadToEndAsync()).Should().Be(last);
        test.Connection.Handled.Should().Be(0, "the connection is closed");
    }

    private static HostingOptions LastPacketsOptions() => new()
    {
        PacketLimits = Options(perSecond: 10, closeAt: 40, perHeader: 10), MaxQueuedSendBytes = 64 * 1024 * 1024
    };

    [Fact]
    public async Task Connection_Disabled_LimitsNothingAsync()
    {
        var options = new HostingOptions { PacketLimits = Options(perSecond: 1, closeAt: 2, perHeader: 1) };
        options.PacketLimits.Enabled = false;
        await using var test = await LimitedConnection.StartAsync(options);

        for (var i = 0; i < 50; i++) await test.SendAsync(new Pong());

        await TestServerWait.UntilAsync(() => test.Connection.Handled == 50, "50 Pongs handled");
        test.Connection.Dropped.Should().BeEmpty();
        test.Connection.Closing.IsCompleted.Should().BeFalse();
    }

    private static class TestServerWait
    {
        public static async Task UntilAsync(Func<bool> condition, string what)
        {
            var timeout = DateTime.UtcNow.AddSeconds(10);
            while (!condition())
            {
                if (DateTime.UtcNow > timeout) throw new TimeoutException(what);
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }
    }

    private sealed class LimitedConnection : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TcpClient _client = new();
        private readonly Channel<object> _packets = Channel.CreateUnbounded<object>();
        private long _startWrites;

        private LimitedConnection(HostingOptions options)
        {
            Connection = new TestConnection(new ServerClock(new FakeTimeProvider()), _packets, options,
                new LevelLogger());
        }

        public TestConnection Connection { get; }

        public static async Task<LimitedConnection> StartAsync(HostingOptions options)
        {
            var ct = TestContext.Current.CancellationToken;
            var test = new LimitedConnection(options);
            test._client.ReceiveBufferSize = 8 * 1024; // small: a client that does not read stops the writer soon
            test._listener.Start();
            await test._client.ConnectAsync((IPEndPoint)test._listener.LocalEndpoint, ct);
            var accepted = await test._listener.AcceptTcpClientAsync(ct);
            accepted.SendBufferSize = 0; // Windows takes a whole write of any size if it has a buffer; Linux, its minimum
            test.Socket = accepted.Client;
            test.Connection.Init(accepted);
            await test.Connection.StartAsync(ct);
            // the phase (2 bytes) and the handshake (13 bytes): sent on another thread, and never if a test closes first
            await test._client.GetStream().ReadExactlyAsync(new byte[15], ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct);
            test._startWrites = test.Connection.SocketWrites;
            return test;
        }

        /// <summary>The server's side of the connection</summary>
        public Socket Socket { get; private set; } = null!;

        public int Unread => _packets.Reader.Count;

        public void ShutdownSend() => _client.Client.Shutdown(SocketShutdown.Send);

        /// <summary>A write is on its way that the client, which does not read, does not let end</summary>
        public async Task WriterWaitsAsync()
        {
            await TestServerWait.UntilAsync(() => Connection.SocketWrites > _startWrites, "the writer started");
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Socket.SafeHandle.IsClosed.Should().BeFalse("the writer waits for the client");
        }

        /// <returns>The bytes queued</returns>
        public long QueueMoreThanTheSocketTakes()
        {
            var packet = new Attack();
            const int count = 200_000;
            for (var i = 0; i < count; i++) Connection.Send(packet);
            return (long)count * packet.GetSize();
        }

        /// <summary>The bytes the client gets until the end</summary>
        public async Task<long> ReadToEndAsync()
        {
            var ct = TestContext.Current.CancellationToken;
            var buffer = new byte[64 * 1024];
            var total = 0L;
            while (await _client.GetStream().ReadAsync(buffer, ct).AsTask().WaitAsync(TimeSpan.FromSeconds(10), ct) is
                   var read and > 0) total += read;
            return total;
        }

        public ValueTask SendAsync(object packet)
        {
            _packets.Writer.TryWrite(packet); // false once the connection ended
            return ValueTask.CompletedTask;
        }

        public async ValueTask DisposeAsync()
        {
            await Connection.StopAsync(CancellationToken.None);
            Connection.Dispose();
            _client.Dispose();
            _listener.Dispose();
        }
    }

    /// <summary>The time stands still (a fake clock): every packet is in the same second</summary>
    private sealed class TestConnection(ServerClock clock, Channel<object> packets, HostingOptions options,
        LevelLogger log)
        : Connection(log, new HeaderPacketReader(packets), options)
    {
        private int _handled;
        private int _onCloses;

        public LevelLogger Log { get; } = log;
        public int OnCloses => Volatile.Read(ref _onCloses);

        public int Handled => Volatile.Read(ref _handled);
        public List<byte?> Dropped { get; } = [];

        protected override void OnHandshakeFinished()
        {
        }

        protected override Task OnCloseAsync(bool expected = true)
        {
            Interlocked.Increment(ref _onCloses);
            return Task.CompletedTask;
        }

        protected override Task OnReceiveAsync(IPacketSerializable packet)
        {
            Interlocked.Increment(ref _handled);
            return Task.CompletedTask;
        }

        protected override void OnPacketDropped(byte? header) => Dropped.Add(header);

        protected override ServerClock GetClock() => clock;
    }

    /// <summary>Keeps every message; no level is "enabled", so the connection does not write each packet to it</summary>
    private sealed class LevelLogger : ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Enqueue((logLevel, formatter(state, exception)));
    }

    /// <summary>The packets of the test, until the client's side of the socket ends as in the real reader</summary>
    private sealed class HeaderPacketReader(Channel<object> packets) : IPacketReader
    {
        public IAsyncEnumerable<object> EnumerateAsync(Stream stream, CancellationToken token = default)
        {
            _ = EndWithTheStreamAsync(stream, token);
            return packets.Reader.ReadAllAsync(token);
        }

        private async Task EndWithTheStreamAsync(Stream stream, CancellationToken token)
        {
            try
            {
                await stream.CopyToAsync(Stream.Null, token);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // the end too
            }

            packets.Writer.TryComplete();
        }

        public bool TryGetHeader(object packet, out byte header)
        {
            header = packet switch { Pong => 0xFE, Attack => 0x02, _ => 0 };
            return header != 0;
        }
    }
}
