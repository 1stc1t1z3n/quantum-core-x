using AwesomeAssertions;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using QuantumCore.Networking;
using Xunit;

namespace E2E;

/// <summary>
/// SEC-03 and SEC-04 of docs/qa/matriz-seguranca-e2e.md: a packet of the original client that we do not define yet
/// is skipped by its size and the connection stays (S1-49); a header that no protocol has closes it, as the
/// original does (input.cpp, UNKNOWN HEADER).
/// </summary>
public sealed class UnknownPacketTests(TestServer server) : IClassFixture<TestServer>
{
    private const byte Warp = 0x41; // the town warp: the client sends it, we have no handler for it yet

    [Fact]
    public async Task Sec04_OriginalPacketWeDoNotDefine_IsSkippedAndTheNextOneRunsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("trocar", "Trocar", ct);
        await using var _ = bot;
        var player = server.Player("Trocar");
        await server.GiveItemAsync(player, TestServer.Sword);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);
        var to = (ushort)(slot.Position + 10);

        // a packet of the original client that we do not define, and an ItemMove in the same write
        await bot.SendRawAsync(Then(Original(Warp), Move(slot, to)), ct);

        await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword && i.Position == to,
            HeadlessClient.DefaultTimeout, ct);
        player.GetItem(slot.Window, to).Should().NotBeNull();
        // still connected: a command is answered
        await bot.ChatAsync("/depois", ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("depois"), HeadlessClient.DefaultTimeout, ct);
    }

    [Fact]
    public async Task Sec03_UnknownHeader_ClosesTheConnectionAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("desconhecido", "Desconhecido", ct);
        await using var _ = bot;
        var player = server.Player("Desconhecido");
        await server.GiveItemAsync(player, TestServer.Sword);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);
        var to = (ushort)(slot.Position + 10);
        OriginalClientPackets.Sizes.Should().NotContainKey(0xEE);

        await bot.SendRawAsync(Then([0xEE], Move(slot, to)), ct);

        var wait = () => bot.WaitForAsync<ChatOutcoming>(_ => false, HeadlessClient.DefaultTimeout, ct);
        await wait.Should().ThrowAsync<IOException>();
        // without a size the ItemMove behind it cannot be found
        player.GetItem(slot.Window, to).Should().BeNull();
        server.Logs.Should().Contain(l => l.Contains("unknown header 0xEE"));
    }

    private static byte[] Original(byte header)
    {
        var bytes = new byte[OriginalClientPackets.Sizes[header]];
        bytes[0] = header;
        return bytes;
    }

    private static byte[] Move(SetItem from, ushort to)
    {
        var move = new ItemMove
        {
            FromWindow = from.Window, FromPosition = from.Position, ToWindow = from.Window, ToPosition = to, Count = 1
        };
        var bytes = new byte[move.GetSize()];
        move.Serialize(bytes);
        return bytes;
    }

    private static byte[] Then(byte[] first, byte[] second) => [..first, ..second];
}
