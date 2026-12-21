using System.Buffers;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Packets;
using QuantumCore.Core.Networking;
using QuantumCore.Core.Packets;
using QuantumCore.Networking;
using QuantumCore.Networking.Cipher;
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

    [Fact]
    public async Task WhenTheCipherTurnsOn_ThereIsStillOneWriterAsync()
    {
        // after the accept a second writer could start next to the first, and two sealed at once
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, key.ExportPkcs8PrivateKeyPem(), TestContext.Current.CancellationToken);
            using var negotiator = CipherNegotiator.Create(
                new HostingOptions { Cipher = new CipherOptions { Mode = CipherPolicy.Optional, Realm = "r", KeyFile = file } },
                HostingOptions.MODE_GAME, NullLogger.Instance)!;
            await TurnOnWithASlowPacketBehindAsync(negotiator, false);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task AnAcceptQueuedWhileTheWriterIsEmptyingTheQueue_StillTurnsTheCipherOnAsync()
    {
        // the writer is inside a flush when the accept is queued: it must still send the empty record with it
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, key.ExportPkcs8PrivateKeyPem(), TestContext.Current.CancellationToken);
            using var negotiator = CipherNegotiator.Create(
                new HostingOptions { Cipher = new CipherOptions { Mode = CipherPolicy.Optional, Realm = "r", KeyFile = file } },
                HostingOptions.MODE_GAME, NullLogger.Instance)!;
            await TurnOnWithASlowPacketBehindAsync(negotiator, true);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task WithTheCipherOn_TheSendBuffersGoBackClearedAsync()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, key.ExportPkcs8PrivateKeyPem(), TestContext.Current.CancellationToken);
            using var negotiator = CipherNegotiator.Create(
                new HostingOptions { Cipher = new CipherOptions { Mode = CipherPolicy.Optional, Realm = "r", KeyFile = file } },
                HostingOptions.MODE_GAME, NullLogger.Instance)!;
            var pool = new RecordingPool();
            await using var test = await Pair.StartAsync(negotiator: negotiator, pool: pool);
            var ct = TestContext.Current.CancellationToken;
            await test.Connection.StartAsync(ct);
            await test.ReadAsync(new GcPhase().GetSize() + new GcHandshake(0, 0, 0).GetSize());
            test.Connection.FinishHandshake();
            using var local = CipherKeyAgreement.CreateEphemeral();
            (await test.Connection.HandleCipherHelloAsync(new CipherHello { Point = CipherKeyAgreement.ExportPoint(local) }, ct))
                .Should().BeTrue();
            test.Connection.Send(new CharacterMoveOut { Vid = 2 });
            test.Connection.Close();
            await test.ReadToEndAsync();
            await test.Connection.StopAsync(ct).WaitAsync(Limit, ct);
            await test.Connection.ExecuteTask!.WaitAsync(Limit, ct);

            var returned = pool.Returned.ToArray();
            returned.Should().Contain(false, "what was sent in the clear before the cipher is not cleared: only the cipher pays");
            returned.Should().Contain(true, "after the accept, what leaves is the text of a player");
            returned.Last().Should().BeTrue();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task WithTheCipherOff_TheSendBuffersGoBackAsTheyAreAsync()
    {
        var pool = new RecordingPool();
        await using var test = await Pair.StartAsync(pool: pool);
        var ct = TestContext.Current.CancellationToken;
        await test.Connection.StartAsync(ct);
        await test.ReadAsync(new GcPhase().GetSize() + new GcHandshake(0, 0, 0).GetSize());
        test.Connection.Send(new CharacterMoveOut { Vid = 2 });
        test.Connection.Close();
        (await test.ReadToEndAsync()).Should().NotBeEmpty();
        await test.Connection.StopAsync(ct).WaitAsync(Limit, ct);
        await test.Connection.ExecuteTask!.WaitAsync(Limit, ct);

        pool.Returned.Should().NotBeEmpty().And.OnlyContain(clear => !clear);
    }

    private sealed class RecordingPool : ArrayPool<byte>
    {
        public ConcurrentQueue<bool> Returned { get; } = new();
        public override byte[] Rent(int minimumLength) => new byte[minimumLength];
        public override void Return(byte[] array, bool clearArray = false) => Returned.Enqueue(clearArray);
    }

    private static async Task TurnOnWithASlowPacketBehindAsync(CipherNegotiator negotiator, bool writerRunning)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var test = await Pair.StartAsync(negotiator: negotiator);
        await test.Connection.StartAsync(ct);
        await test.ReadAsync(new GcPhase().GetSize() + new GcHandshake(0, 0, 0).GetSize());
        test.Connection.FinishHandshake();
        using var local = CipherKeyAgreement.CreateEphemeral();
        var hello = new CipherHello { Point = CipherKeyAgreement.ExportPoint(local) };
        using var slow = new SlowPacket();

        if (writerRunning)
        {
            // the writer is inside the serialization of the slow packet when the accept enters the queue behind it
            test.Connection.Send(slow);
            (await slow.Started.WaitAsync(Limit, ct)).Should().BeTrue();
            (await test.Connection.HandleCipherHelloAsync(hello, ct)).Should().BeTrue();
            test.Connection.Send(new CharacterMoveOut { Vid = 2 });
            slow.Go.Set();
        }
        else
        {
            // the accept and the slow packet in one flush: the writer sends the accept alone and comes back for the other
            test.Connection.Ticking = true;
            (await test.Connection.HandleCipherHelloAsync(hello, ct)).Should().BeTrue();
            test.Connection.Send(slow);
            test.Connection.EndTick();
            test.Connection.Ticking = false;
            (await slow.Started.WaitAsync(Limit, ct)).Should().BeTrue();
            test.Connection.Send(new CharacterMoveOut { Vid = 2 });
            await Task.Delay(100, ct); // time for a second writer, if one could start
            slow.Go.Set();
        }

        test.Connection.Close();
        var wire = await test.ReadToEndAsync();
        if (writerRunning)
        {
            wire[..4].Should().Equal("slow"u8.ToArray()); // left in the clear before the accept
            wire = wire[4..];
        }

        wire[0].Should().Be(0xF7);
        // the connection has ended with all that was queued sent, and the cipher went with it
        await test.Connection.StopAsync(ct).WaitAsync(Limit, ct); // the reader of this test reads nothing: the stop ends the loop
        await test.Connection.ExecuteTask!.WaitAsync(Limit, ct);
        test.Connection.CipherReleased.Should().BeTrue();
        var accept = new CipherAccept { Fingerprint = wire[2..10], Point = wire[10..75], Signature = wire[75..139] };
        var transcript = CipherSigning.Transcript(CipherService.Game, "r", CipherServerMode.Optional,
            CipherSigning.Wire(hello), CipherSigning.AcceptSignedBytes(accept));
        CipherSession.TryCreate(local, accept.Point, transcript, CipherRole.Client, out var client).Should().BeTrue();
        using var session = client!;
        var plain = new List<byte>();
        var opened = new byte[CipherConstants.MaxRecordPlaintext];
        for (var at = 139; at < wire.Length;)
        {
            CipherSession.TryReadLength(wire.AsSpan(at), session.NextMayBeEmpty, out var length).Should().BeTrue();
            var record = wire.AsSpan(at, length + CipherConstants.RecordOverhead);
            session.TryOpen(record, opened, out var n).Should().BeTrue();
            plain.AddRange(opened.AsSpan(0, n));
            at += record.Length;
        }

        byte[] expected = writerRunning
            ? Bytes(new CharacterMoveOut { Vid = 2 })
            : [.. "slow"u8, .. Bytes(new CharacterMoveOut { Vid = 2 })];
        plain.Should().Equal(expected, "they leave in the order of the queue");
    }

    /// <summary>Holds the writer of the connection until <see cref="Go"/></summary>
    private sealed class SlowPacket : IPacketSerializable, IDisposable
    {
        public SemaphoreSlim Started { get; } = new(0);
        public ManualResetEventSlim Go { get; } = new();
        public static byte Header => (byte)'s';
        public static byte? SubHeader => null;
        public static int SubHeaderOffset => 0;
        public static bool HasStaticSize => true;
        public static bool HasSequence => false;

        public void Serialize(byte[] bytes, in int offset = 0)
        {
            Started.Release();
            Go.Wait(Limit);
            "slow"u8.CopyTo(bytes.AsSpan(offset));
        }

        public ushort GetSize() => 4;

        public static T Deserialize<T>(ReadOnlySpan<byte> bytes, in int offset = 0) where T : IPacketSerializable =>
            throw new NotSupportedException();

        public static ValueTask<object> DeserializeFromStreamAsync(Stream stream) => throw new NotSupportedException();

        public void Dispose()
        {
            Started.Dispose();
            Go.Dispose();
        }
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

        public static async Task<Pair> StartAsync(int? maxQueued = null, TimeSpan? lastSend = null,
            CipherNegotiator? negotiator = null, ArrayPool<byte>? pool = null)
        {
            var ct = TestContext.Current.CancellationToken;
            var options = new HostingOptions();
            if (maxQueued is { } max) options.MaxQueuedSendBytes = max;
            var pair = new Pair
            {
                Connection = new TestConnection(options) 
                    { LastSendTimeout = lastSend ?? TimeSpan.FromSeconds(5), Negotiator = negotiator, SendPool = pool ?? ArrayPool<byte>.Shared }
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

        public void FinishHandshake() => HandleHandshake(new GcHandshakeData
            { Handshake = Handshake, Time = _clock.Elapsed, Delta = TimeSpan.Zero }).Should().BeTrue();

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
