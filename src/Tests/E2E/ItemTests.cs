using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Refine;
using QuantumCore.API.Packets.Sash;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.World.Entities;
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
    /// F2-01: a sword with a socket and 2 bonuses keeps them through the client (SetItem), a drop and a pickup,
    /// and the database (read again from the rows).
    /// </summary>
    [Fact]
    public async Task ItemWithBonuses_DroppedPickedUpSavedAndReadAgain_KeepsTheBonusesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("bonus", "Bonus", ct);
        await using var _ = bot;
        var player = server.Player("Bonus");
        int[] sockets = [28030, 0, 0];
        ItemAttribute[] bonuses =
            [new(1, 500), new(53, -10), default, default, default, default, default];
        var given = await server.GiveItemAsync(player, TestServer.Sword, i =>
        {
            i.Sockets = [.. sockets];
            i.Attributes = [.. bonuses];
        });
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);
        ShouldCarry(slot);

        await bot.SendAsync(new ItemDrop { Window = slot.Window, Position = slot.Position, Count = slot.Count }, ct);
        var ground = await bot.WaitForAsync<GroundItemAdd>(g => g.ItemId == TestServer.Sword,
            HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new ItemPickup { Vid = ground.Vid }, ct);
        ShouldCarry(await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword,
            HeadlessClient.DefaultTimeout, ct));

        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        using var scope = server.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IItemRepository>().GetItemAsync(given.Id);
        saved.Should().NotBeNull();
        saved.Sockets.Should().Equal(sockets);
        saved.Attributes.Should().Equal(bonuses);

        void ShouldCarry(SetItem packet)
        {
            packet.Sockets.Should().Equal(sockets);
            packet.Bonuses.Select(b => new ItemAttribute(b.BonusId, b.Value)).Should().Equal(bonuses);
        }
    }

    /// <summary>
    /// F2-02: wearing a sword with +500 HP and 10 % critical among its bonuses raises the points the client gets
    /// (CharacterPoints); taking it off puts them back.
    /// </summary>
    [Fact]
    public async Task WearItemWithBonuses_ClientSeesThePoints_TakeItOff_BackAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("armeiro", "Armeiro", ct);
        await using var _ = bot;
        var player = server.Player("Armeiro");
        var maxHp = player.GetPoint(EPoint.MAX_HP);
        player.GetPoint(EPoint.CRITICAL_PERCENTAGE).Should().Be(0);
        await server.GiveItemAsync(player, TestServer.Sword, i =>
        {
            i.Attributes[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 500);
            i.Attributes[1] = new ItemAttribute((byte)EApplyType.CRITICAL_PCT, 10);
        });
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);

        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.MAX_HP] == maxHp + 500 &&
            p.Points[(int)EPoint.CRITICAL_PERCENTAGE] == 10, HeadlessClient.DefaultTimeout, ct);
        var worn = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword && i.Position != slot.Position,
            HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ItemUse { Window = worn.Window, Position = worn.Position }, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.MAX_HP] == maxHp &&
            p.Points[(int)EPoint.CRITICAL_PERCENTAGE] == 0, HeadlessClient.DefaultTimeout, ct);
    }

    /// <summary>
    /// F2-17: a stone used on a sword (ItemUseToItem) goes in its first open socket and is used up; wearing the sword
    /// then gives the stone's 5 % penetration in CharacterPoints. The roll is fixed on the server player (30 % holds).
    /// </summary>
    [Fact]
    public async Task StoneInASword_ThenWorn_ClientSeesThePenetrationAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("engastador", "Engastador", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Engastador");
        player.RollInclusive = (min, _) => min; // 1: the stone holds
        await server.GiveItemAsync(player, TestServer.PenetrationStone);
        var stone = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.PenetrationStone,
            HeadlessClient.DefaultTimeout, ct);
        await server.GiveItemAsync(player, TestServer.Sword, i => i.Sockets = [1, 1, 0]);
        var sword = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);

        await bot.SendAsync(new ItemUseToItem
        {
            SourceWindow = stone.Window, SourcePosition = stone.Position, TargetWindow = sword.Window,
            TargetPosition = sword.Position,
        }, ct);
        await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword && i.Sockets[0] == TestServer.PenetrationStone,
            HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<SetItem>(i => i.ItemId == 0 && i.Window == stone.Window && i.Position == stone.Position,
            HeadlessClient.DefaultTimeout, ct); // the stone is used up

        await bot.SendAsync(new ItemUse { Window = sword.Window, Position = sword.Position }, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.PENETRATE_PERCENTAGE] == 5,
            HeadlessClient.DefaultTimeout, ct);
    }

    /// <summary>
    /// F2-17: an add bonus item used on a sword (ItemUseToItem) gives it a bonus from <c>item_attr.txt</c> and is used
    /// up; wearing the sword then gives the bonus in CharacterPoints. The rolls are fixed on the server player: the
    /// lowest (it works, level 1: 1 % critical).
    /// </summary>
    [Fact]
    public async Task AddBonusOnASword_ThenWorn_ClientSeesTheBonusAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("abencoador", "Abencoador", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Abencoador");
        player.RollInclusive = (min, _) => min;
        await server.GiveItemAsync(player, TestServer.AddBonus);
        var scroll = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.AddBonus,
            HeadlessClient.DefaultTimeout, ct);
        await server.GiveItemAsync(player, TestServer.Sword);
        var sword = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);
        var before = player.GetPoint(EPoint.CRITICAL_PERCENTAGE);

        await bot.SendAsync(new ItemUseToItem
        {
            SourceWindow = scroll.Window, SourcePosition = scroll.Position, TargetWindow = sword.Window,
            TargetPosition = sword.Position,
        }, ct);
        await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword &&
                                             i.Bonuses[0].BonusId == (byte)EApplyType.CRITICAL_PCT &&
                                             i.Bonuses[0].Value == 1, HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<SetItem>(i => i.ItemId == 0 && i.Window == scroll.Window && i.Position == scroll.Position,
            HeadlessClient.DefaultTimeout, ct); // the add item is used up

        await bot.SendAsync(new ItemUse { Window = sword.Window, Position = sword.Position }, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.CRITICAL_PERCENTAGE] == before + 1,
            HeadlessClient.DefaultTimeout, ct);
    }

    /// <summary>
    /// F2-24: the cleaning scroll used on a sash that absorbed the armour (ItemUseToItem): the client gets the sash
    /// without the absorbed item and its bonuses, with its absorption, and the scroll is used up; the database too
    /// </summary>
    [Fact]
    public async Task SashClean_ForgetsTheAbsorbedItem_ScrollUsedUpAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("limpador", "Limpador", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Limpador");
        var given = await server.GiveItemAsync(player, TestServer.Sash, s =>
        {
            s.Sockets[0] = 15;
            s.Sockets[1] = (int)TestServer.Armour;
            s.Attributes[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 500);
        });
        var sash = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sash, HeadlessClient.DefaultTimeout, ct);
        await server.GiveItemAsync(player, TestServer.SashClean);
        var scroll = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.SashClean,
            HeadlessClient.DefaultTimeout, ct);

        await bot.SendAsync(new ItemUseToItem
        {
            SourceWindow = scroll.Window, SourcePosition = scroll.Position, TargetWindow = sash.Window,
            TargetPosition = sash.Position,
        }, ct);

        var cleaned = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sash && i.Sockets[1] == 0,
            HeadlessClient.DefaultTimeout, ct);
        cleaned.Sockets[0].Should().Be(15, "the absorption stays");
        cleaned.Bonuses.Should().OnlyContain(b => b.BonusId == 0 && b.Value == 0);
        await bot.WaitForAsync<SetItem>(i => i.ItemId == 0 && i.Window == scroll.Window && i.Position == scroll.Position,
            HeadlessClient.DefaultTimeout, ct); // used up
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        using var scope = server.Services.CreateScope();
        var row = await scope.ServiceProvider.GetRequiredService<IItemRepository>().GetItemAsync(given.Id);
        (row!.Sockets[1], row.Attributes[0].Type).Should().Be((0, (byte)0));
    }

    /// <summary>
    /// F2-05: a player near another puts on a body armour, then a body costume over it, then takes the costume off:
    /// the other one sees (CharacterUpdate) the armour, the costume, and the armour again
    /// </summary>
    [Fact]
    public async Task BodyCostume_TheNeighbourSeesItAndTheArmourAgainAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("desfile", "Desfile", ct);
        await using var _ = bot;
        var (viewer, _) = await server.EnterGameAsync("plateia", "Plateia", ct);
        await using var __ = viewer;
        var player = server.Player("Desfile");
        await viewer.WaitForAsync<SpawnCharacter>(s => s.Vid == player.Vid, HeadlessClient.DefaultTimeout, ct);

        await WearAsync(bot, player, TestServer.Armour, ct);
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[0] == TestServer.Armour,
            HeadlessClient.DefaultTimeout, ct);
        var costume = await WearAsync(bot, player, TestServer.BodyCostume, ct);
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[0] == TestServer.BodyCostume,
            HeadlessClient.DefaultTimeout, ct);
        player.Player.BodyPart.Should().Be(TestServer.BodyCostume);

        await bot.SendAsync(new ItemUse { Window = costume.Window, Position = costume.Position }, ct);
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[0] == TestServer.Armour,
            HeadlessClient.DefaultTimeout, ct);
        player.Inventory.EquipmentWindow.Costume.Should().BeNull();
    }

    /// <summary>
    /// F2-05: a worn costume with a duration (REAL_TIME) shows in /costume and gets its end; once past it the server
    /// takes the costume away by itself: the player sees the slot empty, the other one the armour again
    /// </summary>
    [Fact]
    public async Task TimedCostume_ExpiresAndTheNeighbourSeesTheArmourAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("efemero", "Efemero", ct);
        await using var _ = bot;
        var (viewer, _) = await server.EnterGameAsync("testemunha", "Testemunha", ct);
        await using var __ = viewer;
        var player = server.Player("Efemero");
        await viewer.WaitForAsync<SpawnCharacter>(s => s.Vid == player.Vid, HeadlessClient.DefaultTimeout, ct);
        await WearAsync(bot, player, TestServer.Armour, ct);
        // taken here, so the armour seen at the end is the one sent after the costume left, not this one
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[0] == TestServer.Armour,
            HeadlessClient.DefaultTimeout, ct);
        var worn = await WearAsync(bot, player, TestServer.TimedCostume, ct);
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[0] == TestServer.TimedCostume,
            HeadlessClient.DefaultTimeout, ct);
        // its end, sent once set: in its own SetItem, or already in the one of the wear when the tick (once a
        // second) saw the costume in the bag first; the test waited for a second one there, which never came
        if (worn.Sockets[0] == 0)
        {
            await bot.WaitForAsync<SetItem>(i => i.Position == worn.Position && i.Sockets[0] != 0,
                HeadlessClient.DefaultTimeout, ct);
        }
        await bot.ChatAsync("/costume", ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains("BODY: Timed Costume"),
            HeadlessClient.DefaultTimeout, ct);

        // ponytail: the end moved to the past instead of a day's wait; the tick reads it within a second
        player.Inventory.EquipmentWindow.Costume!.Sockets[0] = 1;

        await bot.WaitForAsync<SetItem>(i => i.Position == worn.Position && i.ItemId == 0,
            HeadlessClient.DefaultTimeout, ct);
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[0] == TestServer.Armour,
            HeadlessClient.DefaultTimeout, ct);
        player.Inventory.EquipmentWindow.Costume.Should().BeNull();
    }

    /// <summary>
    /// F2-04: a player puts on a sash of 19 % and the one next to them sees it with the bigger effect (5th part
    /// 1004: vnum − 85000 + 1000); taken off, the part goes back to 0
    /// </summary>
    [Fact]
    public async Task Sash_TheNeighbourSeesItAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("faixa", "Faixa", ct);
        await using var _ = bot;
        var (viewer, _) = await server.EnterGameAsync("vizinho", "Vizinho", ct);
        await using var __ = viewer;
        var player = server.Player("Faixa");
        await viewer.WaitForAsync<SpawnCharacter>(s => s.Vid == player.Vid, HeadlessClient.DefaultTimeout, ct);

        await server.GiveItemAsync(player, TestServer.Sash, sash => sash.Sockets[0] = 19);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sash, HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        var worn = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sash && i.Position != slot.Position,
            HeadlessClient.DefaultTimeout, ct);
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[4] == 1004,
            HeadlessClient.DefaultTimeout, ct);
        player.Inventory.EquipmentWindow.Sash.Should().NotBeNull();

        await bot.SendAsync(new ItemUse { Window = worn.Window, Position = worn.Position }, ct);
        await viewer.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.Parts[4] == 0,
            HeadlessClient.DefaultTimeout, ct);
        player.Inventory.EquipmentWindow.Sash.Should().BeNull();
    }

    /// <summary>
    /// F2-04: at the NPC two grade 4 sashes combine over the network: the window opens, both go in (the reply has
    /// the price and the 11-16 % range), the refine succeeds and the client sees the first one at 16 %, the second
    /// gone and the 500 000 gold taken
    /// </summary>
    [Fact]
    public async Task Sash_CombinedAtTheNpcAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("combinar", "Combinar", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Combinar");
        var npc = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == npc.Vid, HeadlessClient.DefaultTimeout, ct);
        var first = await server.GiveItemAsync(player, TestServer.Sash, s => s.Sockets[0] = 11);
        var second = await server.GiveItemAsync(player, TestServer.Sash, s => s.Sockets[0] = 11);
        var gold = player.GetPoint(EPoint.GOLD);
        await server.OnTheTickAsync(() => player.AddPoint(EPoint.GOLD, 600_000));
        player.RollInclusive = (min, max) => min == 1 ? 1 : max; // success, the highest absorption

        await server.OnTheTickAsync(() => player.SashWindow.Open(player, npc, combination: true));
        await bot.WaitForAsync<SashReply>(r => r.Event == SashEvent.Open && r.Combination == 1,
            HeadlessClient.DefaultTimeout, ct);
        foreach (var (item, slot) in new[] { (first, (byte)0), (second, (byte)1) })
        {
            await bot.SendAsync(new SashRequest
            {
                Action = SashAction.Add, Slot = slot, ItemWindow = WindowType.INVENTORY, ItemCell = (ushort)item.Position,
            }, ct);
        }

        var added = await bot.WaitForAsync<SashReply>(r => r.Event == SashEvent.Added && r.Slot == 1,
            HeadlessClient.DefaultTimeout, ct);
        (added.Price, added.ResultVnum, added.MinAbsorption, added.MaxAbsorption)
            .Should().Be((500_000u, TestServer.Sash, 11u, 16u));
        await bot.SendAsync(new SashRequest { Action = SashAction.Refine }, ct);

        await bot.WaitForAsync<SashReply>(r => r.Event == SashEvent.Refined && r.MaxAbsorption == 100,
            HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<SetItem>(i => i.Position == first.Position && i.Sockets[0] == 16,
            HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<SetItem>(i => i.Position == second.Position && i.ItemId == 0,
            HeadlessClient.DefaultTimeout, ct);
        player.GetPoint(EPoint.GOLD).Should().Be(gold + 100_000);
    }

    /// <summary>
    /// F2-03: at the blacksmith over the network. The bot gives a sword to the NPC, the window shows the real chance
    /// and cost, the confirmation works (next vnum, material and yang gone); the second time it fails and the sword is
    /// destroyed. The client sees the item, then the result command.
    /// </summary>
    [Fact]
    public async Task Refine_AtTheBlacksmithAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("ferreiro", "Ferreiro", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Ferreiro");
        var smith = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == smith.Vid, HeadlessClient.DefaultTimeout, ct);
        server.Services.GetRequiredService<RefineTables>().Blacksmiths.Add(TestServer.WildDog);
        var sword = await server.GiveItemAsync(player, TestServer.RefineSword, s => s.Sockets[0] = 9);
        var material = await server.GiveItemAsync(player, TestServer.RefineMaterial, s => s.Count = 5);
        var gold = player.GetPoint(EPoint.GOLD);
        await server.OnTheTickAsync(() => player.AddPoint(EPoint.GOLD, 30_000));

        player.RollInclusive = (min, _) => min; // works
        await bot.SendAsync(new ItemGive { TargetVid = smith.Vid, Window = sword.Window, Position = (ushort)sword.Position, Count = 1 }, ct);
        var offer = await bot.WaitForAsync<RefineInformation>(null, HeadlessClient.DefaultTimeout, ct);
        (offer.Type, offer.Position, offer.ResultVnum, offer.Cost, offer.Probability, offer.MaterialCount,
            offer.Materials[0].Vnum, offer.Materials[0].Count)
            .Should().Be((0, (byte)sword.Position, TestServer.RefineSword + 1, 10_000, 60, 1, TestServer.RefineMaterial, 2u));
        await bot.SendAsync(new RefineRequest { Position = offer.Position, Type = offer.Type }, ct);
        await bot.WaitForAsync<SetItem>(i => i.Position == sword.Position && i.ItemId == TestServer.RefineSword + 1 &&
                                             i.Sockets[0] == 9, HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<ChatOutcoming>(c => c.Message == "RefineSuceeded", HeadlessClient.DefaultTimeout, ct);
        material.Count.Should().Be(3);
        player.GetPoint(EPoint.GOLD).Should().Be(gold + 20_000);

        player.RollInclusive = (_, max) => max; // fails
        await bot.SendAsync(new ItemGive { TargetVid = smith.Vid, Window = sword.Window, Position = (ushort)sword.Position, Count = 1 }, ct);
        offer = await bot.WaitForAsync<RefineInformation>(o => o.SourceVnum == TestServer.RefineSword + 1,
            HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new RefineRequest { Position = offer.Position, Type = offer.Type }, ct);
        await bot.WaitForAsync<SetItem>(i => i.Position == sword.Position && i.ItemId == 0, HeadlessClient.DefaultTimeout, ct);
        await bot.WaitForAsync<ChatOutcoming>(c => c.Message == "RefineFailed", HeadlessClient.DefaultTimeout, ct);
        player.GetItem(sword.Window, (ushort)sword.Position).Should().BeNull();
        (material.Count, player.GetPoint(EPoint.GOLD)).Should().Be(((byte)1, gold + 10_000));
    }

    /// <summary>Gives the item and wears it (ItemUse); returns where the client sees it worn</summary>
    private async Task<SetItem> WearAsync(HeadlessClient bot, IPlayerEntity player, uint vnum, CancellationToken ct)
    {
        await server.GiveItemAsync(player, vnum);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == vnum, HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        return await bot.WaitForAsync<SetItem>(i => i.ItemId == vnum && i.Position != slot.Position,
            HeadlessClient.DefaultTimeout, ct);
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
