using AwesomeAssertions;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>F2-15: the target board asks for the drop list of the selected monster</summary>
public sealed class TargetInfoTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task SelectedMonster_SendsItsDropsOncePerTargetEvery3SecondsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("olheiro", "Olheiro", ct);
        await using var _ = bot;
        var player = server.Player("Olheiro");
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new TargetInfoLoad { Vid = dog.Vid }, ct);
        var info = await bot.WaitForAsync<TargetInfo>(i => i.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);

        info.Race.Should().Be(TestServer.WildDog);
        info.ItemVnum.Should().Be(TestServer.WildDogListedItem);
        info.Count.Should().Be(TestServer.WildDogListedItemCount);

        // a second request for the same target right away gets no answer
        await bot.SendAsync(new TargetInfoLoad { Vid = dog.Vid }, ct);
        await bot.SyncAsync(ct);
        bot.PacketLog.Count(p => !p.Sent && p.Packet is TargetInfo).Should().Be(1);
    }
}
