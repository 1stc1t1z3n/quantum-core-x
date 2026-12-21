using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Game.Packets.General;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

/// <summary>
/// S2-01: the reader takes what has arrived in one read, up to its buffer, and must hand out the same packets at the
/// same moment however the bytes were cut on the way.
/// </summary>
public class PacketReaderTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private static readonly Attack Attack = new() { Vid = 1_000_000, SkillMotion = (ESkill)53, Unknown = [1, 2] };
    private static readonly ShopBuy Buy = new() { Position = 24, Count = 10 };

    private static readonly ChatIncoming Chat = new()
        { MessageType = ChatMessageType.NORMAL, Message = new string('a', 200) + "end" };

    private static readonly ShopOpen Open = new()
    {
        Vid = 1234,
        Items =
        [
            .. Enumerable.Range(0, 40).Select(i => new ShopItem
            {
                ItemId = (uint)i, Price = 50, Count = 1, Position = (byte)i,
                Bonuses = [.. Enumerable.Range(0, 7).Select(_ => new ItemBonus())]
            })
        ]
    };

    /// <summary>With a sequence byte, a sub header, a size, bigger than the buffer, and a sub header after the size</summary>
    private static readonly object[] Mixed =
        [Attack, Buy, Chat, Open, new ShopNotEnoughMoney(), new CharacterDead { Vid = 7 }, Attack];

    private static readonly byte[] MixedBytes =
        [.. Bytes(Attack), .. Bytes(Buy), .. Bytes(Chat), .. Bytes(Open), .. Bytes(new ShopNotEnoughMoney()),
            .. Bytes(new CharacterDead { Vid = 7 }), .. Bytes(Attack)];

    [Theory]
    [InlineData(1, 4096)]
    [InlineData(1, 16)]
    [InlineData(3, 32)]
    [InlineData(17, 32)]
    [InlineData(int.MaxValue, 16)] // each packet but the smallest is bigger than the buffer
    [InlineData(int.MaxValue, 4096)]
    public async Task Packets_AreTheSameHoweverTheBytesArriveAsync(int bytesPerRead, int bufferSize)
    {
        await using var stream = new ChunkStream([.. MixedBytes.Chunk(bytesPerRead)]);

        var results = await Reader(bufferSize).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(TestContext.Current.CancellationToken);

        results.Select(x => x.GetType()).Should().Equal(Mixed.Select(x => x.GetType()));
        results.SelectMany(x => Bytes((IPacketSerializable)x)).Should().Equal(MixedBytes);
    }

    [Fact]
    public async Task PacketsThatArrivedTogether_TakeOneReadAsync()
    {
        byte[] bytes = [.. Enumerable.Repeat(Bytes(Attack), 50).SelectMany(x => x)];
        await using var stream = new ChunkStream([bytes]);

        var results = await Reader().EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(TestContext.Current.CancellationToken);

        results.Should().HaveCount(50);
        stream.Reads.Should().Be(2, "the packets, then the end");
    }

    public static TheoryData<int> CutsOfAttack => [.. Enumerable.Range(0, Attack.GetSize() + 1)];

    [Theory]
    [MemberData(nameof(CutsOfAttack))]
    public async Task ConnectionThatEndsInThePacket_EndsTheReadNormallyAsync(int length)
    {
        var log = new MessageLog();
        var bytes = Bytes(Attack);
        await using var stream = new ChunkStream(length == 0 ? [] : [bytes[..length]]);

        var results = await Reader(log: log).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(TestContext.Current.CancellationToken);

        // the packet is complete without its sequence byte
        results.Should().HaveCount(length >= bytes.Length - 1 ? 1 : 0);
        var where = length == 0 || length == bytes.Length ? "header" : length == bytes.Length - 1 ? "sequence" : "body";
        log.Messages.Should().ContainSingle(x => x.StartsWith("Connection was", StringComparison.Ordinal))
            .Which.Should().Be($"Connection was closed while reading a packet {where}. This may be fine");
    }

    [Theory]
    [InlineData(1)] // no size
    [InlineData(2)]
    [InlineData(3)] // the size, no sub header
    public async Task ConnectionThatEndsBeforeTheSubHeader_EndsTheReadNormallyAsync(int length)
    {
        var log = new MessageLog();
        await using var stream = new ChunkStream([Bytes(Open)[..length]]);

        var results = await Reader(log: log).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(TestContext.Current.CancellationToken);

        results.Should().BeEmpty();
        log.Messages.Should().Contain("Connection was closed while reading a packet sub header. This may be fine");
    }

    [Fact]
    public async Task CompletePacket_IsHandedOutWithoutWaitingForMoreAsync()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new TcpClient();
        await client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, TestContext.Current.CancellationToken);
        using var server = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken);
        await using var packets = Reader().EnumerateAsync(server.GetStream(), TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        var bytes = Bytes(Attack);

        // without its sequence byte
        await client.Client.SendAsync(bytes.AsMemory(0, bytes.Length - 1), TestContext.Current.CancellationToken);
        (await packets.MoveNextAsync().AsTask().WaitAsync(Timeout, TestContext.Current.CancellationToken)).Should().BeTrue();
        packets.Current.Should().BeEquivalentTo(Attack);

        // the sequence byte, and the next packet with the first byte of a third
        await client.Client.SendAsync(new[] { bytes[^1] }.Concat(bytes).Append(bytes[0]).ToArray(),
            TestContext.Current.CancellationToken);
        (await packets.MoveNextAsync().AsTask().WaitAsync(Timeout, TestContext.Current.CancellationToken)).Should().BeTrue();
        packets.Current.Should().BeEquivalentTo(Attack);
        client.Close();
        (await packets.MoveNextAsync().AsTask().WaitAsync(Timeout, TestContext.Current.CancellationToken)).Should().BeFalse();
    }

    [Fact]
    public async Task WhileAPacketIsHandled_NoMoreThanTheBufferIsReadAsync()
    {
        byte[] bytes = [.. Enumerable.Repeat(Bytes(Attack), 50).SelectMany(x => x)];
        using var stream = new MemoryStream(bytes);

        await foreach (var _ in Reader(64).EnumerateAsync(stream, TestContext.Current.CancellationToken))
        {
            stream.Position.Should().Be(64);
            break;
        }
    }

    [Fact]
    public async Task CallerThatStopsAtAPacket_GivesTheBufferBackEmptyAsync()
    {
        // a flood breaks out of the loop: the buffer was never given back. 1 MiB: no other test shares its pool
        await using var stream = new ChunkStream([[.. Bytes(Attack), .. Bytes(Chat)]]);

        await foreach (var _ in Reader(1024 * 1024).EnumerateAsync(stream, TestContext.Current.CancellationToken))
        {
            stream.LastBuffer.Should().Contain((byte)'a', "the chat was read ahead");
            break;
        }

        stream.LastBuffer.Should().OnlyContain(x => x == 0);
    }

    [Fact]
    public async Task ConnectionClosedByTheHandler_HandsOutNothingItHadReadAheadAsync()
    {
        // a wrong handshake closes the socket only: a packet sent together with it must not reach its handler
        await using var stream = new ChunkStream([[.. Bytes(Buy), .. Bytes(Buy), .. Bytes(Buy)]]);
        var handled = 0;

        await foreach (var _ in Reader().EnumerateAsync(stream, TestContext.Current.CancellationToken))
        {
            handled++;
            await stream.DisposeAsync();
        }

        handled.Should().Be(1);
    }

    [Fact]
    public async Task Shutdown_HandsOutNothingItHadReadAheadAsync()
    {
        await using var stream = new ChunkStream([[.. Bytes(Buy), .. Bytes(Buy), .. Bytes(Buy)]]);
        using var stopping = new CancellationTokenSource();
        var handled = 0;

        var read = async () =>
        {
            await foreach (var _ in Reader().EnumerateAsync(stream, stopping.Token))
            {
                handled++;
                await stopping.CancelAsync();
            }
        };

        await read.Should().ThrowAsync<OperationCanceledException>();
        handled.Should().Be(1);
    }

    private static byte[] Bytes(IPacketSerializable packet)
    {
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);
        return bytes;
    }

    private static PacketReader Reader(int bufferSize = 4096, ILogger<PacketReader>? log = null)
    {
        Type[] types =
        [
            typeof(Attack), typeof(ShopBuy), typeof(ChatIncoming), typeof(ShopOpen), typeof(ShopNotEnoughMoney),
            typeof(CharacterDead)
        ];
        var services = new ServiceCollection()
            .AddKeyedSingleton<IPacketManager>("test", new PacketManager(NullLogger<PacketManager>.Instance, types))
            .BuildServiceProvider();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new("BufferSize", bufferSize.ToString())]).Build();
        return new PacketReader("test", log ?? NullLogger<PacketReader>.Instance, configuration, services);
    }

    /// <summary>One chunk per read at most, as a socket gives what has arrived; then the end</summary>
    private sealed class ChunkStream(byte[][] chunks) : MemoryStream
    {
        private readonly Queue<ReadOnlyMemory<byte>> _chunks = new(chunks.Select(x => new ReadOnlyMemory<byte>(x)));
        private ReadOnlyMemory<byte> _current;

        public int Reads { get; private set; }
        public byte[] LastBuffer { get; private set; } = [];

        public override async ValueTask<int> ReadAsync(Memory<byte> destination,
            CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(!CanRead, this);
            cancellationToken.ThrowIfCancellationRequested();
            Reads++;
            if (MemoryMarshal.TryGetArray<byte>(destination, out var array)) LastBuffer = array.Array!;
            await Task.Yield();
            if (_current.IsEmpty && !_chunks.TryDequeue(out _current)) return 0;
            var count = Math.Min(destination.Length, _current.Length);
            _current[..count].CopyTo(destination);
            _current = _current[count..];
            return count;
        }
    }

    private sealed class MessageLog : ILogger<PacketReader>
    {
        public ConcurrentQueue<string> Messages { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Enqueue(formatter(state, exception));
    }
}
