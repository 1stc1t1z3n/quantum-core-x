using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Packets;
using QuantumCore.Game.Persistence;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

public sealed class ItemTests(TestServer server) : IClassFixture<TestServer>
{
    /// <summary>
    /// Drop the whole stack and pick it up again: the item is back in the inventory and its row is in the
    /// database with the right owner (SEC-52, fixed by S1-12).
    /// </summary>
    [Fact]
    public async Task DropWholeStackAndPickUp_ItemBackInInventoryAndDatabaseAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, character) = await server.EnterGameAsync("mercador", "Mercador", ct);
        await using var _ = bot;
        var player = server.Player("Mercador");
        await server.GiveItemAsync(player, TestServer.Sword);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);

        await bot.SendAsync(new ItemDrop { Window = slot.Window, Position = slot.Position, Count = slot.Count }, ct);
        var ground = await bot.WaitForAsync<GroundItemAdd>(g => g.ItemId == TestServer.Sword,
            HeadlessClient.DefaultTimeout, ct);
        player.GetItem(slot.Window, slot.Position).Should().BeNull();

        await bot.SendAsync(new ItemPickup { Vid = ground.Vid }, ct);
        var picked = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword,
            HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<GroundItemRemove>(g => g.Vid == ground.Vid, HeadlessClient.DefaultTimeout, ct);

        var inInventory = player.GetItem(picked.Window, picked.Position);
        inInventory.Should().NotBeNull();
        inInventory.ItemId.Should().Be(TestServer.Sword);

        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync(); // writes are write-behind
        using var scope = server.Services.CreateScope();
        var rows = await scope.ServiceProvider.GetRequiredService<GameDbContext>().Items.AsNoTracking()
            .Where(i => i.ItemId == TestServer.Sword && i.PlayerId == character.Id) // other tests here use swords too
            .ToListAsync(ct);
        rows.Should().ContainSingle();
        rows[0].Id.Should().Be(inInventory.Id);
        rows[0].PlayerId.Should().Be(character.Id);
        rows[0].Window.Should().Be((byte)WindowType.INVENTORY);
        rows[0].Position.Should().Be(picked.Position);
    }

    /// <summary>
    /// S2-16: the drop packet carries the won field of the original client. A drop with won is ignored (won does not
    /// exist yet), a normal drop works, and the packets after each one are still read in step.
    /// </summary>
    [Fact]
    public async Task DropWithWonThenDrop_ConnectionStaysInStepAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("largador", "Largador", ct);
        await using var _ = bot;
        var player = server.Player("Largador");
        await server.GiveItemAsync(player, TestServer.Sword);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);

        await bot.SendAsync(new ItemDrop { Window = slot.Window, Position = slot.Position, Won = 5 }, ct);
        await bot.SyncAsync(ct);
        player.GetItem(slot.Window, slot.Position).Should().NotBeNull();

        await bot.SendAsync(new ItemDrop { Window = slot.Window, Position = slot.Position, Count = slot.Count }, ct);
        await bot.SyncAsync(ct);
        var ground = await bot.WaitForAsync<GroundItemAdd>(g => g.ItemId == TestServer.Sword,
            HeadlessClient.DefaultTimeout, ct);
        player.GetItem(slot.Window, slot.Position).Should().BeNull();

        // Pick it up again: a sword left on the ground shows up for the next bot that spawns here
        await bot.SendAsync(new ItemPickup { Vid = ground.Vid }, ct);
        await bot.WaitForAsync<GroundItemRemove>(g => g.Vid == ground.Vid, HeadlessClient.DefaultTimeout, ct);
    }
}
