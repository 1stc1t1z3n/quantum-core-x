using System.Buffers;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Game.Packets.General;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

public class NetworkingTests
{
    internal static IPacketReader GetReader(int bufferSize = 32, Type[]? packetTypes = null)
    {
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "Mode", HostingOptions.MODE_GAME }, { "BufferSize", bufferSize.ToString() }
                })
                .Build())
            .AddLogging()
            .AddSingleton<IHostEnvironment>(_ => new HostingEnvironment())
            .AddKeyedSingleton<IPacketManager>(HostingOptions.MODE_GAME, (provider, _) =>
            {
                // the server's reader: the original client's packets we do not define are skipped (SEC-04)
                return new PacketManager(provider.GetRequiredService<ILogger<PacketManager>>(),
                    packetTypes ?? [typeof(Attack), typeof(CharacterDead), typeof(ChatIncoming), typeof(ShopBuy)],
                    skippedSizes: OriginalClientPackets.Sizes);
            })
            .AddKeyedSingleton<IPacketReader, PacketReader>(HostingOptions.MODE_GAME)
            .BuildServiceProvider();
        return services.GetRequiredKeyedService<IPacketReader>(HostingOptions.MODE_GAME);
    }

    [Fact]
    public async Task SimpleAsync()
    {
        var obj = new Attack { Unknown = [0, 0], Vid = 1_000_000, SkillMotion = (ESkill)53 };
        var size = obj.GetSize();
        var bytes = new byte[size];
        obj.Serialize(bytes);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader(16).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(1);
        results[0].Should().BeEquivalentTo(obj);
    }

    [Fact]
    public async Task SubPacketAsync()
    {
        var obj = new ShopBuy { Position = 24, Count = 10 };
        var size = obj.GetSize();
        var bytes = new byte[size];
        obj.Serialize(bytes);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader().EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(1);
        results[0].Should().BeEquivalentTo(obj);
    }

    /// <summary>
    /// TPacketGCShop puts the subheader after the WORD size: the client side (headless client) reads the three shop
    /// packets and the packet after them in step
    /// </summary>
    [Fact]
    public async Task SubHeaderAfterTheSize_IsReadAsync()
    {
        var open = new ShopOpen { Vid = 1234 };
        for (var i = 0; i < open.Items.Length; i++)
        {
            open.Items[i] = new ShopItem
            {
                ItemId = (uint)i, Price = 50, Count = 1, Position = (byte)i,
                Bonuses = [.. Enumerable.Range(0, 7).Select(_ => new ItemBonus())]
            };
        }

        byte[] bytes =
        [
            .. Bytes(open), .. Bytes(new ShopNotEnoughMoney()), .. Bytes(new ShopNoSpaceLeft()),
            .. Bytes(new CharacterDead { Vid = 7 })
        ];

        using var stream = new MemoryStream(bytes);
        var results = await GetReader(packetTypes: ShopClientPackets)
            .EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(4);
        results[0].Should().BeOfType<ShopOpen>().Which.Should().BeEquivalentTo(open);
        results[1].Should().BeOfType<ShopNotEnoughMoney>();
        results[2].Should().BeOfType<ShopNoSpaceLeft>();
        results[3].Should().BeOfType<CharacterDead>().Which.Vid.Should().Be(7);
    }

    /// <summary>A shop packet whose size is not 4 means the reader lost step: it stops there</summary>
    [Fact]
    public async Task ShopPacketWithAnotherSize_EndsTheReadAsync()
    {
        byte[] bytes = [0x26, 0x05, 0x00, 0x05, 0x0e, 7, 0, 0, 0];

        using var stream = new MemoryStream(bytes);
        var results = await GetReader(packetTypes: ShopClientPackets)
            .EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().BeEmpty();
    }

    private static byte[] Bytes<T>(T packet) where T : IPacketSerializable
    {
        var bytes = new byte[packet.GetSize()];
        packet.Serialize(bytes);
        return bytes;
    }

    private static readonly Type[] ShopClientPackets =
        [typeof(ShopOpen), typeof(ShopNotEnoughMoney), typeof(ShopNoSpaceLeft), typeof(CharacterDead)];

    [Fact]
    public async Task MultipleWithSequenceAsync()
    {
        var obj = new Attack { Vid = 1_000_000, SkillMotion = (ESkill)5, Unknown = [0, 0] };
        var size = obj.GetSize();
        var bytes = new byte[size * 2];
        obj.Serialize(bytes);
        obj.Serialize(bytes, size);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader().EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(2);
        results.Should().AllBeEquivalentTo(obj);
    }

    [Fact]
    public async Task DynamicAsync()
    {
        var obj = new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "Hello New World!" };
        var size = obj.GetSize();
        var bytes = new byte[size]; // GetSize already covers the sequence byte
        obj.Serialize(bytes);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader(4096).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(1);
        results[0].Should().BeEquivalentTo(obj);
    }

    [Theory]
    [InlineData(60_000)] // above NetworkingConstants.BufferSize (4096)
    [InlineData(0)] // below the fixed part of the packet
    public async Task DynamicSizeOutsideTheBuffer_EndsTheReadWithoutReadingThePayloadAsync(int declaredSize)
    {
        // SEC-05. ChatIncoming: header 0x03, ushort Size (whole packet), byte MessageType, message, sequence
        var bytes = new byte[64];
        bytes[0] = 0x03;
        BitConverter.TryWriteBytes(bytes.AsSpan(1), (ushort)declaredSize).Should().BeTrue();

        using var stream = new MemoryStream(bytes);
        var results = await GetReader().EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        // the read ends (and with it the connection) right after the size: no buffer grows with the declared size, and
        // no more is read than the one buffer (32) that held it
        results.Should().BeEmpty();
        stream.Position.Should().Be(32);
    }

    [Fact]
    public async Task UnknownHeader_EndsTheReadAsync()
    {
        // Without a size there is no next header to find, so the connection ends (SEC-03 / original UNKNOWN HEADER)
        var attack = new Attack { Unknown = [0, 0], Vid = 1_000_000, SkillMotion = (ESkill)53 };
        var bytes = new byte[1 + attack.GetSize()]; // the valid packet after it is not read
        bytes[0] = 0xEE;
        attack.Serialize(bytes, 1);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader().EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        OriginalClientPackets.Sizes.Should().NotContainKey(0xEE);
        results.Should().BeEmpty();
    }

    public static TheoryData<byte> OriginalHeaders => [..OriginalClientPackets.Sizes.Keys.Order()];

    [Theory]
    [MemberData(nameof(OriginalHeaders))]
    public async Task OriginalPacketWeDoNotDefine_IsSkippedBySizeAsync(byte header)
    {
        // SEC-04: the packet as the original client sends it, then one we define; the buffer (32) is smaller than
        // the largest skipped packet (mark upload, 773)
        var attack = new Attack { Unknown = [0, 0], Vid = 1_000_000, SkillMotion = (ESkill)53 };
        var size = OriginalClientPackets.Sizes[header];
        var bytes = new byte[size + attack.GetSize()];
        bytes.AsSpan(0, size).Fill(0xEE);
        bytes[0] = header;
        attack.Serialize(bytes, size);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader().EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        // the marker, for the packet limits of the connection, then the next packet
        results.Should().HaveCount(2);
        results[0].Should().BeSameAs(SkippedPacket.For(header));
        results[1].Should().BeEquivalentTo(attack);
        stream.Position.Should().Be(bytes.Length);
    }

    [Fact]
    public async Task OriginalPacketWeDoNotDefine_IsLoggedInDebugOnlyAsync()
    {
        var log = new DebugLogger<PacketReader>();
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddSingleton<ILogger<PacketReader>>(log)
            .AddKeyedSingleton<IPacketManager>(HostingOptions.MODE_GAME, (_, _) =>
                new PacketManager(NullLogger<PacketManager>.Instance, [typeof(Attack)],
                    skippedSizes: OriginalClientPackets.Sizes))
            .AddKeyedSingleton<IPacketReader, PacketReader>(HostingOptions.MODE_GAME)
            .BuildServiceProvider();
        var reader = services.GetRequiredKeyedService<IPacketReader>(HostingOptions.MODE_GAME);
        var bytes = new byte[OriginalClientPackets.Sizes[0x1B]]; // exchange
        bytes[0] = 0x1B;

        using var stream = new MemoryStream(bytes);
        await reader.EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        log.Entries.Should().Contain(e => e.Level == LogLevel.Debug && e.Message.Contains("Skipped packet 0x1B"));
        log.Entries.Should().NotContain(e => e.Level > LogLevel.Debug);
    }

    [Fact]
    public void OriginalPackets_HoldNoHeaderTheGameServerDefines()
    {
        // a defined packet is read as itself; its entry is left over and should go when the packet is defined
        var defined = ProtocolPackets.Game(EDirection.INCOMING)
            .Select(t => (byte)t.GetProperty(nameof(IPacketSerializable.Header))!.GetValue(null)!);
        OriginalClientPackets.Sizes.Keys.Should().NotIntersectWith(defined);
    }

    [Fact]
    public void SkippedPacket_HasItsHeaderForTheLimits()
    {
        GetReader().TryGetHeader(SkippedPacket.For(0x41), out var header).Should().BeTrue();
        header.Should().Be(0x41);
    }

    [Fact]
    public void PacketManagerWithoutSkippedSizes_SkipsNothing()
    {
        // the headless client reads the server's packets: an unknown one there is a bug, not a feature we lack
        new PacketManager(NullLogger<PacketManager>.Instance, [typeof(Attack)])
            .TryGetSkippedSize(0x1B, out _).Should().BeFalse();
    }

    [Fact]
    public async Task ReadString_StopsAtItsSizeAsync()
    {
        // The pooled buffer still holds an earlier packet past this string's size (other connections too):
        // a string without a terminator must not run into it
        var buffer = new byte[64];
        Array.Fill(buffer, (byte)'x');
        buffer[^1] = 0;
        using var stream = new MemoryStream("abc"u8.ToArray());

        var value = await stream.ReadStringFromStreamAsync(buffer, 3);

        value.Should().Be("abc");
    }

    [Fact]
    public async Task DebugLog_HexHoldsOnlyThisPacketAsync()
    {
        // The reader's buffer is pooled: what an earlier packet (another connection's login) left in it must not
        // reach the Debug log through the untouched gaps of fixed-size fields
        var stale = ArrayPool<byte>.Shared.Rent(4096);
        Array.Fill(stale, (byte)'P');
        ArrayPool<byte>.Shared.Return(stale); // the next Rent on this thread gets it back

        var log = new DebugLogger<PacketReader>();
        var services = new ServiceCollection()
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddSingleton<ILogger<PacketReader>>(log)
            .AddKeyedSingleton<IPacketManager>(HostingOptions.MODE_GAME, (_, _) =>
                new PacketManager(NullLogger<PacketManager>.Instance, [typeof(WhisperIncoming)]))
            .AddKeyedSingleton<IPacketReader, PacketReader>(HostingOptions.MODE_GAME)
            .BuildServiceProvider();
        var reader = services.GetRequiredKeyedService<IPacketReader>(HostingOptions.MODE_GAME);
        var whisper = new WhisperIncoming { NameTo = "Bob", Message = "hi" };
        var bytes = new byte[whisper.GetSize()];
        whisper.Serialize(bytes);

        using var stream = new MemoryStream(bytes);
        await reader.EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        log.Messages.Should().Contain(m => m.Contains("WhisperIncoming"));
        log.Messages.Should().NotContain(m => m.Contains("5050")); // 'P' 'P'
    }

    private sealed class DebugLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IEnumerable<string> Messages => Entries.Select(e => e.Message);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task MultipleAsync()
    {
        var obj = new Attack { Unknown = [0, 0], Vid = 1_000_000, SkillMotion = (ESkill)53 };
        var size = obj.GetSize();
        var bytes = new byte[size + size];
        obj.Serialize(bytes);
        obj.Serialize(bytes, size);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader(16).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(2);
        results[0].Should().BeEquivalentTo(obj);
        results[1].Should().BeEquivalentTo(obj);
    }

    [Fact]
    public async Task MoreThanBufferAsync()
    {
        var obj = new Attack { Unknown = [0, 0], Vid = 1_000_000, SkillMotion = (ESkill)53 };
        var size = obj.GetSize();
        var bytes = new byte[size * 3];
        obj.Serialize(bytes);
        obj.Serialize(bytes, size);
        obj.Serialize(bytes, size * 2);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader(16).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(3);
        results[0].Should().BeEquivalentTo(obj);
        results[1].Should().BeEquivalentTo(obj);
        results[2].Should().BeEquivalentTo(obj);
    }

    [Fact]
    public async Task OddSizeAsync()
    {
        var obj = new CharacterDead { Vid = 1_000_000 };
        var size = obj.GetSize();
        var bytes = new byte[size * 10];
        for (var i = 0; i < 10; i++)
        {
            obj.Serialize(bytes, size * i);
        }

        using var stream = new MemoryStream(bytes);
        var results = await GetReader(16).EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(10);
        results.Should().AllBeEquivalentTo(obj);
    }

    [Fact]
    public async Task DifferentPacketsAsync()
    {
        var charDeadObj = new CharacterDead { Vid = 1_000_000 };
        var attackObj = new Attack { Unknown = [0, 0], Vid = 1_000_000, SkillMotion = (ESkill)53 };
        var charDeadSize = charDeadObj.GetSize();
        var attackSize = attackObj.GetSize();
        var bytes = new byte[charDeadSize + attackSize];
        charDeadObj.Serialize(bytes);
        attackObj.Serialize(bytes, charDeadSize);

        using var stream = new MemoryStream(bytes);
        var results = await GetReader().EnumerateAsync(stream, TestContext.Current.CancellationToken)
            .ToArrayAsync(cancellationToken: TestContext.Current.CancellationToken);

        results.Should().HaveCount(2);
        results[0].Should().BeEquivalentTo(charDeadObj);
        results[1].Should().BeEquivalentTo(attackObj);
    }
}