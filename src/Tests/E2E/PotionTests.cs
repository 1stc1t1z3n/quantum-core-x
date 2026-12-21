using AwesomeAssertions;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// Healing potions as the original: a quick one heals at once, a normal one pays out over time (at most 7 % of the
/// maximum a second), and each takes one of the stack. A full player keeps the potion; a dead one drinks nothing.
/// </summary>
public sealed class PotionTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task QuickPotion_HealsAtOnce_AndIsUsedUpAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("curandeiro", "Curandeiro", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Curandeiro");
        await server.OnTheTickAsync(() => player.Health = 1);
        await server.GiveItemAsync(player, TestServer.QuickPotion);
        var potion = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.QuickPotion, HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ItemUse { Window = potion.Window, Position = potion.Position }, ct);

        await TestServer.WaitUntilAsync(() => Task.FromResult(player.Health == 101), "the quick potion healed", ct);
        await TestServer.WaitUntilAsync(() => Task.FromResult(player.GetItem(potion.Window, potion.Position) is null),
            "the potion was used up", ct);
    }

    [Fact]
    public async Task RedPotion_HealsOverTime_NotAtOnceAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("bebedor", "Bebedor", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Bebedor");
        var maxHp = (long)player.GetPoint(EPoint.MAX_HP);
        await server.OnTheTickAsync(() => player.Health = 1);
        await server.GiveItemAsync(player, TestServer.RedPotion);
        var potion = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.RedPotion, HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ItemUse { Window = potion.Window, Position = potion.Position }, ct);

        await TestServer.WaitUntilAsync(() => Task.FromResult(player.HpRecovery > 0), "the potion was drunk", ct);
        await TestServer.WaitUntilAsync(() => Task.FromResult(player.GetItem(potion.Window, potion.Position) is null),
            "the potion was used up", ct);
        player.Health.Should().BeLessThan(Math.Min(maxHp, 301), "it pays out a second at a time, not at once");
        await TestServer.WaitUntilAsync(() => Task.FromResult(player.HpRecovery == 0 && player.Health >= Math.Min(maxHp, 301)),
            "the whole potion was paid out", ct);
    }

    [Fact]
    public async Task Potion_AtFullHealth_IsNotUsedUpAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("saudavel", "Saudavel", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Saudavel");
        await server.OnTheTickAsync(() => player.Health = player.GetPoint(EPoint.MAX_HP));
        await server.GiveItemAsync(player, TestServer.QuickPotion);
        var potion = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.QuickPotion, HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ItemUse { Window = potion.Window, Position = potion.Position }, ct);
        await bot.SendAsync(new TargetChange { TargetVid = player.Vid }, ct); // a later tick: the use was handled
        await bot.WaitForAsync<SetTarget>(t => t.TargetVid == player.Vid, HeadlessClient.DefaultTimeout, ct);

        player.GetItem(potion.Window, potion.Position).Should().NotBeNull();
    }
}
