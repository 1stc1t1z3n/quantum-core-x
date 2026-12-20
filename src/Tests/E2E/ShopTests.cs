using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Game;
using QuantumCore.Game.World;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

public sealed class ShopTests(TestServer server) : IClassFixture<TestServer>
{
    private const uint Price = 500;

    /// <summary>
    /// Click the shop NPC, buy without gold (NotEnoughMoney, S2-17), then with gold: the sword is in the inventory
    /// and the price is gone. The bot reads the shop packets, whose subheader comes after the size.
    /// </summary>
    [Fact]
    public async Task OpenShopBuyWithoutAndWithGold_NotEnoughMoneyThenTheItemAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("comprador", "Comprador", ct);
        await using var _ = bot;
        var player = server.Player("Comprador");
        await server.OnTheTickAsync(() => player.SetPoint(EPoint.GOLD, 0));

        // The seed has no NPC: a dog keeps the shop. The click event is process-wide (GameEventManager) and the
        // other test servers run in the same process, so it only answers this test's player.
        var shop = new Shop(server.Services.GetRequiredService<IItemManager>(),
            server.Services.GetRequiredService<ILogger<ShopTests>>());
        shop.AddItem(TestServer.Sword, 1, Price);
        GameEventManager.RegisterNpcClickEvent("E2E shop", TestServer.WildDog, (p, vid) =>
        {
            shop.Open(p, vid);
            return Task.CompletedTask;
        }, p => p.Name == "Comprador");
        var keeper = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == keeper.Vid, HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ClickNpc { Vid = keeper.Vid }, ct);
        var open = await bot.WaitForAsync<ShopOpen>(o => o.Vid == keeper.Vid, HeadlessClient.DefaultTimeout, ct);
        var offer = open.Items.Single(i => i.ItemId == TestServer.Sword);
        offer.Price.Should().Be(Price);

        await bot.SendAsync(new ShopBuy { Position = offer.Position, Count = 1 }, ct);
        await bot.WaitForAsync<ShopNotEnoughMoney>(null, HeadlessClient.DefaultTimeout, ct);
        player.Inventory.Items.Should().NotContain(i => i.ItemId == TestServer.Sword);

        await server.OnTheTickAsync(() => player.SetPoint(EPoint.GOLD, Price + 100));
        await bot.SendAsync(new ShopBuy { Position = offer.Position, Count = 1 }, ct);
        await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout, ct);
        await bot.SyncAsync(ct);

        player.Inventory.Items.Should().ContainSingle(i => i.ItemId == TestServer.Sword);
        player.GetPoint(EPoint.GOLD).Should().Be(100);
    }
}
