using AwesomeAssertions;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>The bow as the original: the target (FlyTargeting), then the arrow (Shoot), one arrow spent a shot</summary>
public sealed class ArcheryTests(TestServer server) : IClassFixture<TestServer>
{
    private static readonly TimeSpan Timeout = HeadlessClient.DefaultTimeout;

    [Fact]
    public async Task Archer_HitsADog_AndSpendsAnArrowAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("arqueira", "Arqueira", ct, EPlayerClassGendered.NINJA_FEMALE);
        await using var _ = bot;
        var player = server.Player("Arqueira");
        await WearAsync(bot, player, TestServer.Bow, 1, ct);
        var arrows = await WearAsync(bot, player, TestServer.Arrows, 50, ct);
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 400, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, Timeout, ct);

        await bot.SendAsync(new FlyTargeting { TargetVid = dog.Vid, X = dog.PositionX, Y = dog.PositionY }, ct);
        await bot.SendAsync(new Shoot { Type = 0 }, ct);

        await bot.WaitForAsync<DamageInfo>(d => d.Vid == dog.Vid && d.Damage > 0, Timeout, ct);
        await bot.WaitForAsync<SetItem>(i => i.Position == arrows.Position && i.Count == 49, Timeout, ct);
        dog.Health.Should().BeLessThan((int)dog.Proto.Hp);
    }

    [Fact]
    public async Task Archer_FarPastTheReach_NothingIsSpentAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("arqueiro", "Arqueiro", ct, EPlayerClassGendered.NINJA_MALE);
        await using var _ = bot;
        var player = server.Player("Arqueiro");
        await WearAsync(bot, player, TestServer.Bow, 1, ct);
        await WearAsync(bot, player, TestServer.Arrows, 50, ct);
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 4000, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, Timeout, ct);

        await bot.SendAsync(new FlyTargeting { TargetVid = dog.Vid, X = dog.PositionX, Y = dog.PositionY }, ct);
        await bot.SendAsync(new Shoot { Type = 0 }, ct);
        await bot.SyncAsync(ct);

        dog.Health.Should().Be((int)dog.Proto.Hp);
        player.Inventory.EquipmentWindow.GetItem(EquipmentSlot.ARROW)!.Count.Should().Be(50);
    }

    /// <summary>Gives <paramref name="count"/> of the item and wears it (ItemUse); returns where the client sees it worn</summary>
    private async Task<SetItem> WearAsync(HeadlessClient bot, IPlayerEntity player, uint vnum, byte count,
        CancellationToken ct)
    {
        await server.GiveItemAsync(player, vnum, i => i.Count = count);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == vnum, Timeout, ct);
        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        return await bot.WaitForAsync<SetItem>(i => i.ItemId == vnum && i.Position != slot.Position, Timeout, ct);
    }
}
