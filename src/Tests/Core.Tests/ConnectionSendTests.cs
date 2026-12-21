using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Packets;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>S2-01: one write per tick, at once off the tick, the end of a connection and a client that does not read</summary>
public class ConnectionSendTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task ATick_IsOneWrite_WithThePacketsInOrderAsync()
    {
        await using var test = await Pair.StartAsync();
        test.Connection.Ticking = true;
        // different sizes, one of them with a text
        object[] packets = [.. Enumerable.Range(0, 300).Select(i => i % 3 == 0
            ? (object)new ChatOutcoming { Message = new string('x', i % 50), Vid = (uint)i }
            : new CharacterMoveOut { Vid = (uint)i, Time = 0xFFFFFFFF })];
        var expected = packets.SelectMany(x => Bytes((IPacketSerializable)x)).ToArray();

        foreach (var packet in packets) test.Connection.SendAny(packet);
        await Task.Delay(50, TestContext.Current.CancellationToken); // a writer started too early would have written
        test.Connection.SocketWrites.Should().Be(0, "the tick has not ended");
        test.Connection.EndTick();

        (await test.ReadAsync(expected.Length)).Should().Equal(expected);
        test.Connection.SocketWrites.Should().Be(1);
    }

    [Fact]
    public async Task OffTheTick_LeavesAtOnceAsync()
    {
        await using var test = await Pair.StartAsync();

        var packet = new CharacterMoveOut { Vid = 7 };
        test.Connection.Send(packet);

        (await test.ReadAsync(packet.GetSize())).Should().Equal(Bytes(packet));
    }

    [Fact]
    public async Task FromTheTickAndOffIt_TheOrderIsTheOneOfTheSendsAsync()
    {
        await using var test = await Pair.StartAsync();
        var packets = Enumerable.Range(0, 2000).Select(i => new CharacterMoveOut { Vid = (uint)i }).ToArray();

        for (var i = 0; i < packets.Length; i++)
        {
            test.Connection.Ticking = i % 7 != 0; // writers run while the next packets are queued
            test.Connection.Send(packets[i]);
        }

        test.Connection.EndTick();
        (await test.ReadAsync(packets.Sum(x => x.GetSize()))).Should().Equal(packets.SelectMany(Bytes));
    }

    [Fact]
    public async Task ThePacketsBeforeTheClose_ReachTheClientAsync()
    {
        await using var test = await Pair.StartAsync();
        test.Connection.Ticking = true;
        var packets = Enumerable.Range(0, 1000).Select(i => new CharacterMoveOut { Vid = (uint)i }).ToArray();

        foreach (var packet in packets) test.Connection.Send(packet);
        test.Connection.Close(); // on the tick, before it ends
        test.Connection.Send(new CharacterMoveOut { Vid = 0xDEAD }); // after the close: dropped

        (await test.ReadToEndAsync()).Should().Equal(packets.SelectMany(Bytes), "all of them, then the end");
        await test.Connection.Closing.WaitAsync(Limit, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AClientThatDoesNotRead_IsDisconnected_AndTheSenderNeverWaitsAsync()
    {
        const int limit = 256 * 1024;
        await using var test = await Pair.StartAsync(limit);
        test.Connection.Ticking = true;
        var packet = new CharacterMoveOut();
        var deadline = DateTime.UtcNow + Limit;
        var sent = 0L;

        while (!test.Connection.IsClosed && DateTime.UtcNow < deadline)
        {
            for (var i = 0; i < 400; i++) test.Connection.Send(packet);
            sent += 400 * packet.GetSize();
            test.Connection.EndTick();
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        test.Connection.IsClosed.Should().BeTrue("{0} bytes were sent to a client that reads none", sent);
        await test.Connection.Closing.WaitAsync(Limit, TestContext.Current.CancellationToken);
        test.Connection.Closes.Should().Be(1, "it closes through Close, which saves the player");
        // the socket is closed too: the client reads what its own TCP had, and the end (or a reset)
        (await test.ReadToEndAsync()).Length.Should().BeLessThan((int)sent);
    }

    [Fact]
    public async Task CloseOfAClientThatDoesNotRead_EndsTheSocketAfterTheTimeoutAsync()
    {
        await using var test = await Pair.StartAsync(maxQueued: 256 * 1024 * 1024, lastSend: TimeSpan.FromMilliseconds(200));
        test.Connection.Ticking = true;
        var packet = new CharacterMoveOut();
        var stop = DateTime.UtcNow + Limit;
        // Windows takes the first write whole, whatever its size: the ones after it wait for the client
        for (var writes = 1; writes <= 5; writes++)
        {
            for (var i = 0; i < 200_000; i++) test.Connection.Send(packet); // 5 MB
            test.Connection.EndTick();
            while (writes == 1 && test.Connection.SocketWrites == 0 && DateTime.UtcNow < stop)
                await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        test.Connection.Close();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        test.Connection.SocketClosed.Should().BeFalse("the last packets may still leave");
        while (!test.Connection.SocketClosed && DateTime.UtcNow < stop)
            await Task.Delay(20, TestContext.Current.CancellationToken);

        test.Connection.SocketClosed.Should().BeTrue();
    }

    [Fact]
    public async Task AnAcceptedSocket_HasNoDelayAsync()
    {
        await using var test = await Pair.StartAsync();

        test.Connection.NoDelay.Should().BeTrue("a tick is one write already: Nagle would only hold it back");
    }

    [Theory]
    [InlineData(true)] // the Dispose cancels the read loop, which closes
    [InlineData(false)]
    public async Task ACloseAfterTheDispose_StillRunsOnCloseAsync(bool started)
    {
        // OnCloseAsync saves the player: the disposed timer of the last packets must not skip it
        await using var test = await Pair.StartAsync();
        if (started)
        {
            await test.Connection.StartAsync(TestContext.Current.CancellationToken);
            await test.ReadAsync(15); // the phase and the handshake: the loop runs
        }

        test.Connection.Dispose();
        if (!started) test.Connection.Close();

        await test.Connection.Closing.WaitAsync(Limit, TestContext.Current.CancellationToken);
        test.Connection.Closes.Should().Be(1);
    }

    [Fact]
    public async Task APacketThatFailsToSerialize_LosesOnlyItselfAsync()
    {
        // it ended the sender of the connection: the client got nothing more, without a word in the log
        await using var test = await Pair.StartAsync();
        test.Connection.Ticking = true;
        var good = new CharacterMoveOut { Vid = 1 };

        test.Connection.Send(good);
        test.Connection.Send(new Attack { Unknown = null! });
        test.Connection.Send(good);
        test.Connection.EndTick();

        (await test.ReadAsync(2 * good.GetSize())).Should().Equal([.. Bytes(good), .. Bytes(good)]);
    }

    [Fact]
    public async Task APacketWithoutASize_LosesOnlyItself_AndDoesNotThrowAsync()
    {
        // the size is read by who sends: thrown there, it could take the rest of the tick along
        await using var test = await Pair.StartAsync();
        test.Connection.Ticking = true;
        var good = new CharacterMoveOut { Vid = 1 };

        test.Connection.Send(good);
        test.Connection.Invoking(x => x.Send(new ChatOutcoming { Message = null! })).Should().NotThrow();
        test.Connection.Send(good);
        test.Connection.EndTick();

        (await test.ReadAsync(2 * good.GetSize())).Should().Equal([.. Bytes(good), .. Bytes(good)]);
    }

    private static byte[] Bytes(IPacketSerializable packet)
    {
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);
        return bytes;
    }

    private sealed class Pair : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly TcpClient _client = new();
        public required TestConnection Connection { get; init; }

        public static async Task<Pair> StartAsync(int? maxQueued = null, TimeSpan? lastSend = null)
        {
            var ct = TestContext.Current.CancellationToken;
            var options = new HostingOptions();
            if (maxQueued is { } max) options.MaxQueuedSendBytes = max;
            var pair = new Pair
            {
                Connection = new TestConnection(options) { LastSendTimeout = lastSend ?? TimeSpan.FromSeconds(5) }
            };
            pair._listener.Start();
            await pair._client.ConnectAsync((IPEndPoint)pair._listener.LocalEndpoint, ct);
            pair.Connection.Accept(await pair._listener.AcceptTcpClientAsync(ct));
            return pair;
        }

        public async Task<byte[]> ReadAsync(int count)
        {
            var bytes = new byte[count];
            var ct = TestContext.Current.CancellationToken;
            await _client.GetStream().ReadExactlyAsync(bytes, ct).AsTask().WaitAsync(Limit, ct);
            return bytes;
        }

        public async Task<byte[]> ReadToEndAsync()
        {
            using var all = new MemoryStream();
            var ct = TestContext.Current.CancellationToken;
            try
            {
                await _client.GetStream().CopyToAsync(all, ct).WaitAsync(Limit, ct);
            }
            catch (IOException)
            {
                // a reset ends the stream as well; the caller checks what came before it
            }

            return all.ToArray();
        }

        public ValueTask DisposeAsync()
        {
            Connection.Close();
            Connection.Dispose();
            _client.Dispose();
            _listener.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    // not started: no read loop and no handshake, only what the test sends
    private sealed class TestConnection(HostingOptions options)
        : Connection(NullLogger.Instance, new NoPackets(), options)
    {
        private readonly ServerClock _clock = new(TimeProvider.System);
        private TcpClient? _socket;
        private int _closes;

        public bool Ticking { get; set; }
        public int Closes => _closes;
        public bool SocketClosed => _socket!.Client is null or { Connected: false };

        public bool NoDelay => _socket!.Client.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.NoDelay) is not 0;

        public void Accept(TcpClient socket)
        {
            _socket = socket;
            Init(socket);
        }

        public void EndTick() => FlushTick();

        public void SendAny(object packet)
        {
            if (packet is ChatOutcoming chat) Send(chat);
            else Send((CharacterMoveOut)packet);
        }

        protected override bool FlushesWithTheTick() => Ticking;

        protected override void OnHandshakeFinished()
        {
        }

        protected override Task OnCloseAsync(bool expected = true)
        {
            Interlocked.Increment(ref _closes);
            return Task.CompletedTask;
        }

        protected override Task OnReceiveAsync(IPacketSerializable packet) => Task.CompletedTask;
        protected override ServerClock GetClock() => _clock;
    }

    private sealed class NoPackets : IPacketReader
    {
        public async IAsyncEnumerable<object> EnumerateAsync(Stream stream,
            [EnumeratorCancellation] CancellationToken token = default)
        {
            await Task.Delay(Timeout.Infinite, token);
            yield break;
        }
    }
}
