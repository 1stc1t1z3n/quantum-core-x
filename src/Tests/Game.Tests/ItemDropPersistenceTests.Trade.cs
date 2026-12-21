using System.Net;
using AwesomeAssertions;
using CsCheck;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Exchange;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;
using Xunit;

#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>
/// The trade window (docs/design/trades.md) at the player entities, with the database of
/// <see cref="ItemDropPersistenceTests"/>: each rule of the window, and the invariants of the final step (one unit with
/// both characters, nothing duplicated or lost, whatever the database or the sessions do).
/// </summary>
public partial class ItemDropPersistenceTests
{
    private const uint THREE = 27010; // three cells tall
    private const uint BOUND = 27011; // ITEM_ANTIFLAG_GIVE
    private const uint FILLER = 27012;
    private const uint SECOND_PLAYER = 2;
    private static readonly ExchangeHandler Exchanges = new();

    private PlayerEntity _other = null!;
    private IGameConnection _otherConnection = null!;

    private void TradeProtos()
    {
        _itemManager.GetItem(THREE).Returns(new ItemData { Id = THREE, Size = 3 });
        _itemManager.GetItem(BOUND).Returns(new ItemData { Id = BOUND, Size = 1, AntiFlags = (uint)EAntiFlags.GIVE });
    }

    /// <summary>The second player, on the same map and next to the first, with the gold of both in memory and in the database</summary>
    private async Task GetReadyToTradeAsync(uint gold = 0, uint otherGold = 0)
    {
        TradeProtos();
        await AddPlayerRowAsync(SECOND_PLAYER, "Other");
        _otherConnection = Substitute.For<IGameConnection>();
        _otherConnection.Server.Clock.Returns(_clock);
        _other = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = SECOND_PLAYER, Name = "Other", Empire = EEmpire.CHUNJO, Gold = otherGold },
            _otherConnection);
        _otherConnection.Player.Returns(_other);
        var map = Substitute.For<IMap>();
        _player.Map = _other.Map = map;
        map.GetEntity(_player.Vid).Returns(_player);
        map.GetEntity(_other.Vid).Returns(_other);
        (_player.PositionX, _player.PositionY, _other.PositionX, _other.PositionY) = (100, 100, 400, 100);
        _player.Player.Gold = gold;
        await _db.Players.Where(x => x.Id == PLAYER_ID).ExecuteUpdateAsync(x => x.SetProperty(p => p.Gold, gold), TestContext.Current.CancellationToken);
        await _db.Players.Where(x => x.Id == SECOND_PLAYER).ExecuteUpdateAsync(x => x.SetProperty(p => p.Gold, otherGold), TestContext.Current.CancellationToken);
    }

    private static Task SendAsync(PlayerEntity from, ExchangeAction action, uint arg1 = 0, byte slot = 0,
        WindowType window = WindowType.INVENTORY, ushort cell = 0) =>
        Exchanges.ExecuteAsync(new GamePacketContext<ExchangeRequest>(new ExchangeRequest
        {
            Action = action, Arg1 = arg1, Slot = slot, Window = window, Cell = cell,
        }, from.Connection));

    private async Task StartTradeAsync()
    {
        await SendAsync(_player, ExchangeAction.Start, _other.Vid);
        _player.Trade.Should().NotBeNull();
        _player.Trade.Should().BeSameAs(_other.Trade);
    }

    private static async Task<ItemInstance> HoldAsync(PlayerEntity owner, uint vnum = VNUM, byte count = 1)
    {
        var item = new ItemInstance { ItemId = vnum, Count = count };
        (await owner.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        return item;
    }

    private static Task OfferAsync(PlayerEntity from, ItemInstance item, byte slot) =>
        SendAsync(from, ExchangeAction.ItemAdd, slot: slot, cell: (ushort)item.Position);

    private static ExchangeReply[] RepliesOf(IGameConnection connection) =>
        [.. connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<ExchangeReply>()];

    private static string[] ChatsOf(IGameConnection connection) =>
        [.. connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<ChatOutcoming>().Select(m => m.Message)];

    private async Task<(uint Owner, uint Position)> RowOfAsync(ItemInstance item)
    {
        await Queue.FlushAsync();
        var row = await _db.Items.AsNoTracking().Where(x => x.Id == item.Id).Select(x => new { x.PlayerId, x.Position })
            .SingleAsync();
        return (row.PlayerId, row.Position);
    }

    private async Task<uint> GoldOfAsync(uint player)
    {
        await Queue.FlushAsync();
        return await _db.Players.AsNoTracking().Where(x => x.Id == player).Select(x => x.Gold).SingleAsync();
    }

    /// <summary>Both sides accept; each of them in a trade that is over afterwards</summary>
    private async Task BothAcceptAsync()
    {
        await SendAsync(_player, ExchangeAction.Accept);
        await SendAsync(_other, ExchangeAction.Accept);
    }

    private void TradeIsOver()
    {
        _player.Trade.Should().BeNull();
        _other.Trade.Should().BeNull();
        RepliesOf(_connection).Last().Event.Should().Be(ExchangeEvent.End);
        RepliesOf(_otherConnection).Last().Event.Should().Be(ExchangeEvent.End);
    }

    /// <summary>The traded rows and gold are as they were: nobody got anything, in memory and in the database</summary>
    private async Task NothingChangedAsync(ItemInstance mine, uint position, uint gold, uint otherGold)
    {
        (await RowOfAsync(mine)).Should().Be((PLAYER_ID, position));
        _player.Inventory.GetItem((ushort)position).Should().BeSameAs(mine);
        mine.PlayerId.Should().Be(PLAYER_ID);
        (await GoldOfAsync(PLAYER_ID), await GoldOfAsync(SECOND_PLAYER)).Should().Be((gold, otherGold));
        (_player.Player.Gold, _other.Player.Gold).Should().Be((gold, otherGold));
    }

    // ---- the window: what the original does

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Trade_ItemsAndYangBothWays_OneStep_ThenTheDatabaseHasAll(DatabaseProvider provider)
    {
        await GetReadyToTradeAsync(gold: 1_000, otherGold: 500);
        var sword = await HoldAsync(_player, WEAPON_A);
        var stack = await HoldAsync(_other, VNUM, 7);
        var big = await HoldAsync(_other, THREE);
        await Queue.FlushAsync();
        await StartTradeAsync();

        await OfferAsync(_player, sword, 0);
        await OfferAsync(_other, stack, 5);
        await OfferAsync(_other, big, 2); // three cells down from the first row: slot 2, 6 and 10
        await SendAsync(_player, ExchangeAction.GoldAdd, 300);
        await SendAsync(_other, ExchangeAction.GoldAdd, 50);
        await SendAsync(_player, ExchangeAction.Accept);
        _player.Trade.Should().NotBeNull("only one side accepted");
        await SendAsync(_other, ExchangeAction.Accept);

        TradeIsOver();
        // what the window said to each: its own and the other's item
        RepliesOf(_otherConnection).Where(r => r.Event == ExchangeEvent.ItemAdd).Select(r => (r.IsMe, r.Arg1, r.Cell, r.Arg3))
            .Should().Contain([(0, WEAPON_A, 0, 1), (1, VNUM, 5, 7), (1, THREE, 2, 1)]);
        _player.Inventory.Items.Select(x => x.ItemId).Should().BeEquivalentTo([VNUM, THREE]);
        _other.Inventory.Items.Select(x => x.ItemId).Should().BeEquivalentTo([WEAPON_A]);
        (sword.PlayerId, stack.PlayerId, big.PlayerId).Should().Be((SECOND_PLAYER, PLAYER_ID, PLAYER_ID));
        _player.Player.Gold.Should().Be(1_000 - 300 + 50);
        _other.Player.Gold.Should().Be(500 + 300 - 50);
        // the clients: the slot of what left, the item that came, the points
        _connection.Received().Send(Arg.Is<SetItem>(s => s.ItemId == 0 && s.Position == 0));
        _otherConnection.Received().Send(Arg.Is<SetItem>(s => s.ItemId == WEAPON_A));
        (await RowOfAsync(sword)).Owner.Should().Be(SECOND_PLAYER);
        (await RowOfAsync(stack)).Owner.Should().Be(PLAYER_ID);
        (await RowOfAsync(big)).Owner.Should().Be(PLAYER_ID);
        (await GoldOfAsync(PLAYER_ID), await GoldOfAsync(SECOND_PLAYER)).Should().Be((750u, 750u));
        Queue.StaleRefused.Should().Be(0);
        Queue.DeadLettered.Should().Be(0);
        // each row is where memory has it: what login loads is what they see
        (await RowOfAsync(stack)).Position.Should().Be(stack.Position);
        (await RowOfAsync(sword)).Position.Should().Be(sword.Position);
    }

    [Fact]
    public async Task AcceptOnlyBySomeone_NothingMoves_UntilTheOtherAccepts()
    {
        await GetReadyToTradeAsync(gold: 100);
        var sword = await HoldAsync(_player, WEAPON_A);
        await StartTradeAsync();
        await OfferAsync(_player, sword, 0);

        await SendAsync(_player, ExchangeAction.Accept);
        await SendAsync(_player, ExchangeAction.Accept); // again: nothing

        _player.Trade.Should().NotBeNull();
        sword.PlayerId.Should().Be(PLAYER_ID);
        RepliesOf(_otherConnection).Should().Contain(r => r.Event == ExchangeEvent.Accept && r.IsMe == 0 && r.Arg1 == 1);
        RepliesOf(_connection).Should().Contain(r => r.Event == ExchangeEvent.Accept && r.IsMe == 1 && r.Arg1 == 1);
        await SendAsync(_other, ExchangeAction.Cancel);
        TradeIsOver();
        await NothingChangedAsync(sword, sword.Position, 100, 0);
        ChatsOf(_connection).Should().Contain("Other cancelou a troca.");
    }

    [Fact]
    public async Task Cancel_ClosesBothWindows_OnlyTheOtherIsToldWho()
    {
        await GetReadyToTradeAsync();
        await StartTradeAsync();

        await SendAsync(_player, ExchangeAction.Cancel);

        TradeIsOver();
        ChatsOf(_otherConnection).Should().Contain("Dropper cancelou a troca.");
        ChatsOf(_connection).Should().NotContain(m => m.Contains("cancelou"));
    }

    // ---- what we do better: a change after an acceptance

    [Theory]
    [InlineData("item added by the one who accepted")]
    [InlineData("item added by the other")]
    [InlineData("item removed")]
    [InlineData("yang offered")]
    public async Task AChangeAfterAnAcceptance_AnnulsBothAcceptances_AndTheOtherIsTold(string change)
    {
        await GetReadyToTradeAsync(gold: 1_000, otherGold: 1_000);
        var mine = await HoldAsync(_player, WEAPON_A);
        var extra = await HoldAsync(_player, VNUM);
        var theirs = await HoldAsync(_other, VNUM);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await OfferAsync(_other, theirs, 0);
        await SendAsync(_player, ExchangeAction.Accept);
        var (changer, told) = change == "item added by the other" ? (_other, _player) : (_player, _other);
        var toldConnection = told.Connection;
        _connection.ClearReceivedCalls();
        _otherConnection.ClearReceivedCalls();

        switch (change)
        {
            case "item added by the one who accepted": await OfferAsync(_player, extra, 3); break;
            case "item added by the other": await OfferAsync(_other, await HoldAsync(_other, VNUM), 3); break;
            case "item removed": await SendAsync(_player, ExchangeAction.ItemDel, 0); break;
            case "yang offered": await SendAsync(_player, ExchangeAction.GoldAdd, 10); break;
        }

        _player.Trade.Should().NotBeNull("the window stays open");
        RepliesOf(_connection).Should().Contain(r => r.Event == ExchangeEvent.Accept && r.IsMe == 1 && r.Arg1 == 0);
        RepliesOf(_otherConnection).Should().Contain(r => r.Event == ExchangeEvent.Accept && r.IsMe == 0 && r.Arg1 == 0);
        ChatsOf(toldConnection).Should().Contain($"{changer.Name} alterou a troca. As aceitações foram anuladas.");

        // the second accept alone does not do it: the first one had been annulled
        await SendAsync(_other, ExchangeAction.Accept);
        _player.Trade.Should().NotBeNull();
        mine.PlayerId.Should().Be(PLAYER_ID);
        await SendAsync(_player, ExchangeAction.Accept);
        _player.Trade.Should().BeNull();
        if (change != "item removed") (mine.PlayerId == SECOND_PLAYER).Should().BeTrue();
    }

    [Fact]
    public async Task AChangeWithNobodyAccepted_SaysNothing()
    {
        await GetReadyToTradeAsync();
        var mine = await HoldAsync(_player, WEAPON_A);
        await StartTradeAsync();

        await OfferAsync(_player, mine, 0);

        ChatsOf(_otherConnection).Should().BeEmpty();
    }

    // ---- which items go in the window

    [Fact]
    public async Task OfferRules_OnlyABagItemThatCanBeGiven_InASlotThatIsFree()
    {
        await GetReadyToTradeAsync();
        var sword = await HoldAsync(_player, WEAPON_A);
        var bound = await HoldAsync(_player, BOUND);
        var big = await HoldAsync(_player, THREE);
        var worn = await HoldAsync(_player, WEAPON_B);
        _player.Inventory.RemoveItem(worn);
        var wornAt = (ushort)(_player.Inventory.Size + (ushort)EquipmentSlot.WEAPON);
        worn.Position = wornAt;
        _player.Inventory.SetEquipment(worn, wornAt);
        await StartTradeAsync();

        await OfferAsync(_player, bound, 0); // ITEM_ANTIFLAG_GIVE
        ChatsOf(_connection).Should().Contain("Este item não pode ser trocado.");
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 0, cell: wornAt); // a worn item
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 0, window: WindowType.EQUIPMENT, cell: 4);
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 0, cell: 5_000); // nothing there
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 0, cell: ushort.MaxValue);
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 12, cell: (ushort)sword.Position); // 12 slots: 0 to 11
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 255, cell: (ushort)sword.Position);
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 9, cell: (ushort)big.Position); // 3 cells from row 2
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 0, window: WindowType.UNKNOWN, cell: (ushort)sword.Position);
        RepliesOf(_connection).Should().NotContain(r => r.Event == ExchangeEvent.ItemAdd);

        await OfferAsync(_player, sword, 5);
        await OfferAsync(_player, sword, 6); // already in the window
        await SendAsync(_player, ExchangeAction.ItemAdd, slot: 6, cell: (ushort)(bound.Position)); // no
        await OfferAsync(_player, big, 1); // 1, 5 and 9: 5 is taken by the sword
        RepliesOf(_connection).Where(r => r.Event == ExchangeEvent.ItemAdd).Should().ContainSingle();
        await OfferAsync(_player, big, 2); // 2, 6 and 10
        RepliesOf(_connection).Where(r => r.Event == ExchangeEvent.ItemAdd).Should().HaveCount(2);
    }

    [Fact]
    public async Task RemoveRules_BySlotOfTheItem_AndOnlyOwnItems()
    {
        await GetReadyToTradeAsync();
        var mine = await HoldAsync(_player, THREE);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 1);

        await SendAsync(_other, ExchangeAction.ItemDel, 1); // the other's window has nothing there
        await SendAsync(_player, ExchangeAction.ItemDel, 5); // a cell of the item is not its slot
        await SendAsync(_player, ExchangeAction.ItemDel, 200);
        await SendAsync(_player, ExchangeAction.ItemDel, uint.MaxValue);
        _player.IsHeld(mine).Should().BeTrue();

        await SendAsync(_player, ExchangeAction.ItemDel, 1);

        _player.IsHeld(mine).Should().BeFalse();
        RepliesOf(_otherConnection).Should().Contain(r => r.Event == ExchangeEvent.ItemDel && r.IsMe == 0 && r.Arg1 == 1);
        // its three cells are free again
        await OfferAsync(_player, mine, 2);
        _player.IsHeld(mine).Should().BeTrue();
    }

    [Fact]
    public async Task AnItemInTheWindow_CannotBeMovedUsedDroppedSoldOrEquipped_UntilItComesOut()
    {
        await GetReadyToTradeAsync();
        var sword = await HoldAsync(_player, WEAPON_A);
        await StartTradeAsync();
        await OfferAsync(_player, sword, 0);
        var from = sword.Position;

        _player.IsHeld(sword).Should().BeTrue();
        _player.CanUnequip(sword).Should().BeFalse("the move, the use, the drop and the destroy ask this first");
        (await _player.TakeItemAsync(sword, 1)).Should().BeFalse("a quest takes nothing out of the window");
        await new ItemMoveHandler(NullLogger<ItemMoveHandler>.Instance).ExecuteAsync(
            new GamePacketContext<ItemMove>(new ItemMove
            {
                FromWindow = WindowType.INVENTORY, FromPosition = (ushort)from, ToWindow = WindowType.INVENTORY,
                ToPosition = (ushort)(from + 7), Count = 1,
            }, _connection), TestContext.Current.CancellationToken);
        _player.Inventory.GetItem((ushort)from).Should().BeSameAs(sword);
        var shop = new QuantumCore.Game.World.Shop(_itemManager, NullLogger.Instance);
        await shop.SellAsync(_player, (byte)from);
        _player.Inventory.GetItem((ushort)from).Should().BeSameAs(sword);

        await SendAsync(_player, ExchangeAction.ItemDel, 0);
        _player.IsHeld(sword).Should().BeFalse();
        _player.CanUnequip(sword).Should().BeTrue();
    }

    // ---- yang

    [Fact]
    public async Task YangRules_MoreThanOwned_Zero_AndTheOtherWouldReachTheLimit()
    {
        await GetReadyToTradeAsync(gold: 1_000, otherGold: 1_999_999_500);
        await StartTradeAsync();

        await SendAsync(_player, ExchangeAction.GoldAdd, 1_001);
        RepliesOf(_connection).Should().Contain(r => r.Event == ExchangeEvent.LessGold);
        ChatsOf(_connection).Should().Contain("Não tens esse yang.");
        await SendAsync(_player, ExchangeAction.GoldAdd, 0);
        await SendAsync(_player, ExchangeAction.GoldAdd, uint.MaxValue);
        await SendAsync(_player, ExchangeAction.GoldAdd, 500); // the other would hold 2 000 000 000
        ChatsOf(_connection).Should().Contain("Other ficaria com demasiado yang.");
        RepliesOf(_connection).Should().NotContain(r => r.Event == ExchangeEvent.GoldAdd);

        await SendAsync(_player, ExchangeAction.GoldAdd, 499);
        RepliesOf(_connection).Should().Contain(r => r.Event == ExchangeEvent.GoldAdd && r.IsMe == 1 && r.Arg1 == 499);
        RepliesOf(_otherConnection).Should().Contain(r => r.Event == ExchangeEvent.GoldAdd && r.IsMe == 0 && r.Arg1 == 499);
    }

    // The limit is on what each ends with, and the other's offer counts: a swap of big amounts is fine
    [Fact]
    public async Task YangLimit_IsOnWhatEachEndsWith_NotOnTheSumOfTheOffers()
    {
        await GetReadyToTradeAsync(gold: 1_500_000_000, otherGold: 1_500_000_000);
        await StartTradeAsync();
        await SendAsync(_player, ExchangeAction.GoldAdd, 400_000_000);
        await SendAsync(_other, ExchangeAction.GoldAdd, 400_000_000); // the sum of offers is 0.8 billion, each ends with 1.5

        await BothAcceptAsync();

        TradeIsOver();
        (_player.Player.Gold, _other.Player.Gold).Should().Be((1_500_000_000u, 1_500_000_000u));
    }

    // ---- the last step looks at the real state

    [Fact]
    public async Task NoRoom_ForTheRealSizeOfTheItems_TheTradeIsCancelled_NothingChanges()
    {
        await GetReadyToTradeAsync(gold: 10);
        var big = await HoldAsync(_player, THREE);
        await FillBagLeavingAsync(_other, 2); // two cells free, one under the other: room for 2 cells, not 3
        await StartTradeAsync();
        await OfferAsync(_player, big, 0);
        await SendAsync(_player, ExchangeAction.GoldAdd, 10);

        await BothAcceptAsync();

        TradeIsOver();
        ChatsOf(_connection).Should().Contain("A troca foi cancelada: Other não tem espaço no inventário.");
        await NothingChangedAsync(big, big.Position, 10, 0);
        _other.Inventory.Items.Should().NotContain(big);
    }

    [Fact]
    public async Task RoomThatTheOtherItemsMakeByLeaving_IsRoom_TwoFullBagsCanSwap()
    {
        await GetReadyToTradeAsync();
        var mine = await HoldAsync(_player, THREE);
        var theirs = await HoldAsync(_other, THREE);
        await FillBagLeavingAsync(_player, 0);
        await FillBagLeavingAsync(_other, 0);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await OfferAsync(_other, theirs, 0);

        await BothAcceptAsync();

        TradeIsOver();
        (mine.PlayerId, theirs.PlayerId).Should().Be((SECOND_PLAYER, PLAYER_ID));
        _player.Inventory.GetItem((ushort)theirs.Position).Should().BeSameAs(theirs);
        _other.Inventory.GetItem((ushort)mine.Position).Should().BeSameAs(mine);
        (await RowOfAsync(mine)).Should().Be((SECOND_PLAYER, mine.Position));
        (await RowOfAsync(theirs)).Should().Be((PLAYER_ID, theirs.Position));
    }

    /// <summary>
    /// Fills the bag in memory so that only <paramref name="free"/> cells, in one column of the first page, stay free
    /// (the items that were there stay). The filler rows are not in the database: nothing reads them.
    /// </summary>
    private static async Task FillBagLeavingAsync(PlayerEntity player, int free)
    {
        var inventory = (Inventory)player.Inventory;
        while (inventory.TryPlaceFirstFree(new ItemInstance { ItemId = FILLER, Count = 1 }))
        {
        }

        // the first page's last column, from the bottom: `free` cells in a row
        for (var i = 0; i < free; i++)
        {
            var cell = (ushort)(40 + i * -5 + 4); // 44, 39, 34...
            if (inventory.GetItem(cell) is { ItemId: FILLER } filler)
            {
                inventory.RemoveItem(filler);
            }
        }

        await Task.CompletedTask;
    }

    // The item was changed (a stack taken from, an upgrade, gone) after the window showed it: the trade is
    // cancelled and nothing of it changes hands
    [Theory]
    [InlineData("count")]
    [InlineData("vnum")]
    [InlineData("bonus")]
    [InlineData("gone from the bag")]
    [InlineData("another item in its place")]
    public async Task AnItemChangedAfterTheOffer_CancelsTheTrade_AtTheLastStep(string change)
    {
        await GetReadyToTradeAsync(gold: 20, otherGold: 5);
        var mine = await HoldAsync(_player, VNUM, 5);
        var at = mine.Position;
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await SendAsync(_other, ExchangeAction.GoldAdd, 5);
        await SendAsync(_player, ExchangeAction.Accept);

        // no handler can do these (the item is held): a GM command, a quest, a bug
        switch (change)
        {
            case "count": mine.Count = 4; break;
            case "vnum": mine.ItemId = WEAPON_A; break;
            case "bonus": mine.Attributes[2] = new ItemAttribute(7, 3); break;
            case "gone from the bag": _player.Inventory.RemoveItem(mine); break;
            case "another item in its place":
                _player.Inventory.RemoveItem(mine);
                (await _player.Inventory.PlaceItemAsync(new ItemInstance { ItemId = VNUM, Count = 5 }, (ushort)at))
                    .Should().BeTrue();
                break;
        }

        await SendAsync(_other, ExchangeAction.Accept);

        TradeIsOver();
        ChatsOf(_connection).Should().Contain("A troca foi cancelada: um item de Dropper mudou.");
        _other.Inventory.Items.Should().BeEmpty();
        (_player.Player.Gold, _other.Player.Gold).Should().Be((20u, 5u));
        (await GoldOfAsync(SECOND_PLAYER)).Should().Be(5);
        mine.PlayerId.Should().Be(PLAYER_ID);
    }

    [Fact]
    public async Task YangSpentAfterTheOffer_CancelsTheTrade()
    {
        await GetReadyToTradeAsync(gold: 100);
        await StartTradeAsync();
        await SendAsync(_player, ExchangeAction.GoldAdd, 100);
        await SendAsync(_player, ExchangeAction.Accept);
        _player.Player.Gold = 40; // spent: nothing in the window can do it, a command can

        await SendAsync(_other, ExchangeAction.Accept);

        TradeIsOver();
        ChatsOf(_other.Connection).Should().Contain("A troca foi cancelada: Dropper já não tem o yang oferecido.");
        _other.Player.Gold.Should().Be(0);
    }

    // ---- who can start

    [Fact]
    public async Task Start_OnlyWithAnotherPlayerOfTheMap_Near_AliveAndFree()
    {
        await GetReadyToTradeAsync();

        await SendAsync(_player, ExchangeAction.Start, _player.Vid); // yourself
        await SendAsync(_player, ExchangeAction.Start, 999_999); // nobody
        await SendAsync(_player, ExchangeAction.Start, uint.MaxValue);
        _other.PositionX = 100 + 1_000; // 10 m: as far as the original takes
        await SendAsync(_player, ExchangeAction.Start, _other.Vid);
        _other.PositionX = 100;
        _player.Map!.GetEntity(77).Returns(Substitute.For<IEntity>()); // an NPC or a monster
        await SendAsync(_player, ExchangeAction.Start, 77);
        _player.Trade.Should().BeNull();

        _other.Shop = new QuantumCore.Game.World.Shop(_itemManager, NullLogger.Instance);
        await SendAsync(_player, ExchangeAction.Start, _other.Vid); // at a shop
        _player.Trade.Should().BeNull();
        _other.Shop = null;
        _player.CurrentQuest = Substitute.For<IQuest>();
        await SendAsync(_player, ExchangeAction.Start, _other.Vid); // in a dialog
        _player.Trade.Should().BeNull();
        _player.CurrentQuest = null;
        _other.CurrentQuest = Substitute.For<IQuest>();
        await SendAsync(_player, ExchangeAction.Start, _other.Vid);
        _player.Trade.Should().BeNull();
        _other.CurrentQuest = null;

        _other.Die();
        await SendAsync(_player, ExchangeAction.Start, _other.Vid); // dead
        _player.Trade.Should().BeNull();
        RepliesOf(_connection).Should().BeEmpty("a refused start is as quiet as the original's");
    }

    [Fact]
    public async Task Start_ThenWhileInATrade_NoShopNoSecondTradeNoNpc()
    {
        await GetReadyToTradeAsync();
        await AddPlayerRowAsync(3, "Third");
        var thirdConnection = Substitute.For<IGameConnection>();
        using var third = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = 3, Name = "Third", Empire = EEmpire.CHUNJO }, thirdConnection);
        thirdConnection.Player.Returns(third);
        third.Map = _player.Map;
        _player.Map!.GetEntity(third.Vid).Returns(third);
        third.PositionX = 150;
        await StartTradeAsync();

        await SendAsync(third, ExchangeAction.Start, _player.Vid); // busy: told so, nothing else
        RepliesOf(thirdConnection).Should().ContainSingle(r => r.Event == ExchangeEvent.Already);
        ChatsOf(thirdConnection).Should().ContainSingle(m => m.EndsWith("já está a trocar com outra pessoa."));
        third.Trade.Should().BeNull();
        await SendAsync(_player, ExchangeAction.Start, third.Vid); // already trading
        _player.Trade!.Should().BeSameAs(_other.Trade);
        var shop = new QuantumCore.Game.World.Shop(_itemManager, NullLogger.Instance);
        var keeper = Substitute.For<IEntity>();
        keeper.Map.Returns(_player.Map);
        _player.Map!.GetEntity(88).Returns(keeper);
        shop.Open(_player, 88);
        _player.Shop.Should().BeNull();
        _player.SashWindow.Open(_player, keeper, combination: true);
        _player.SashWindow.IsOpen.Should().BeFalse();
        await new ClickNpcHandler(NullLogger<ClickNpcHandler>.Instance).ExecuteAsync(
            new GamePacketContext<ClickNpc>(new ClickNpc { Vid = 88 }, _connection), TestContext.Current.CancellationToken);
        keeper.DidNotReceive().EntityClass.ToString();
    }

    // Two crossed requests in the same tick: one trade, both sides in it, nothing stuck
    [Fact]
    public async Task CrossedStarts_InTheSameTick_MakeOneTrade()
    {
        await GetReadyToTradeAsync();

        await SendAsync(_player, ExchangeAction.Start, _other.Vid);
        await SendAsync(_other, ExchangeAction.Start, _player.Vid);

        _player.Trade.Should().NotBeNull().And.BeSameAs(_other.Trade);
        RepliesOf(_connection).Should().ContainSingle(r => r.Event == ExchangeEvent.Start);
        RepliesOf(_otherConnection).Should().ContainSingle(r => r.Event == ExchangeEvent.Start);
        RepliesOf(_otherConnection).Should().NotContain(r => r.Event == ExchangeEvent.Already);
        await SendAsync(_other, ExchangeAction.Cancel);
        _player.Trade.Should().BeNull();
        await SendAsync(_other, ExchangeAction.Start, _player.Vid);
        _player.Trade.Should().NotBeNull("a finished trade leaves nothing behind");
    }

    [Fact]
    public async Task OutOfOrder_NoTradeOrUnknownSubheader_IsIgnored()
    {
        await GetReadyToTradeAsync(gold: 5);
        var sword = await HoldAsync(_player, WEAPON_A);

        foreach (var action in new[]
                 {
                     ExchangeAction.ItemAdd, ExchangeAction.ItemDel, ExchangeAction.GoldAdd, ExchangeAction.Accept,
                     ExchangeAction.Cancel, (ExchangeAction)6, (ExchangeAction)7, (ExchangeAction)200,
                 })
        {
            await SendAsync(_player, action, 1, 0, cell: (ushort)sword.Position);
        }

        _player.Trade.Should().BeNull();
        RepliesOf(_connection).Should().BeEmpty();
        _connection.DidNotReceive().Close(Arg.Any<bool>());
        await StartTradeAsync();
        await SendAsync(_player, (ExchangeAction)6, 5); // the won of other servers: nothing
        await SendAsync(_player, (ExchangeAction)200, 5);
        _player.Trade.Should().NotBeNull();
        RepliesOf(_connection).Should().ContainSingle(r => r.Event == ExchangeEvent.Start);
    }

    // ---- what ends a trade by itself

    [Fact]
    public async Task Distance_AtTheTick_EndsTheTrade_ForBoth()
    {
        await GetReadyToTradeAsync();
        await StartTradeAsync();
        _other.PositionX = 100 + 999;
        _player.Trade!.CheckDistance(_player);
        _player.Trade.Should().NotBeNull("999 is still near");

        _other.PositionX = 100 + 1_000;
        _other.Trade!.CheckDistance(_other);

        TradeIsOver();
        ChatsOf(_connection).Should().Contain("A troca foi cancelada: estão demasiado afastados.");
        ChatsOf(_otherConnection).Should().Contain("A troca foi cancelada: estão demasiado afastados.");
    }

    [Fact]
    public async Task Death_OfEither_EndsTheTrade()
    {
        await GetReadyToTradeAsync();
        await StartTradeAsync();

        _other.Die();

        TradeIsOver();
        ChatsOf(_connection).Should().Contain("A troca foi cancelada: Other morreu.");
        await SendAsync(_player, ExchangeAction.Start, _other.Vid); // the dead one: no new trade
        _player.Trade.Should().BeNull();
    }

    [Fact]
    public async Task Warp_AndTheDespawn_EndTheTrade_BeforeTheSave()
    {
        _world.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));
        await GetReadyToTradeAsync();
        await StartTradeAsync();

        _player.Teleport(500, 500);
        _player.Trade.Should().BeNull("the warp ends it before its first await");
        await Warps.DoneAsync(_player);
        TradeIsOver();
        ChatsOf(_otherConnection).Should().Contain("A troca foi cancelada: Dropper saiu.");

        await SendAsync(_other, ExchangeAction.Start, _player.Vid); // it left: no more trades
        _other.Trade.Should().BeNull();
        _other.Trade.Should().BeNull();
        await _other.OnDespawnAsync();
        _other.Trade.Should().BeNull();
    }

    [Fact]
    public async Task Despawn_EndsTheTrade_AndTheOtherSideIsToldWhoLeft()
    {
        await GetReadyToTradeAsync();
        await StartTradeAsync();

        await _other.OnDespawnAsync();

        TradeIsOver();
        ChatsOf(_connection).Should().Contain("A troca foi cancelada: Other saiu.");
    }

    // ---- the last step and the database

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task DatabaseRefusesTheUnit_NeitherHasTheTrade_BothSessionsEnd(DatabaseProvider provider)
    {
        await GetReadyToTradeAsync(gold: 1_000, otherGold: 400);
        var mine = await HoldAsync(_player, WEAPON_A);
        var theirs = await HoldAsync(_other, VNUM, 3);
        await Queue.FlushAsync();
        var (minePosition, theirsPosition) = (mine.Position, theirs.Position);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await OfferAsync(_other, theirs, 0);
        await SendAsync(_player, ExchangeAction.GoldAdd, 300);
        await FailOnAsync(FAIL_UPDATE);

        await BothAcceptAsync();
        await Queue.FlushAsync();
        await StopFailingAsync();

        // memory has the trade for a moment (the queue is write-behind), the database never has it, and both
        // sessions are closed, so what they see next is the database's
        TradeIsOver();
        Queue.DeadLettered.Should().Be(1);
        await WaitUntilAsync(() => _connection.ReceivedCalls().Any(c => c.GetMethodInfo().Name == "Close") &&
                                   _otherConnection.ReceivedCalls().Any(c => c.GetMethodInfo().Name == "Close"));
        (await RowOfAsync(mine)).Should().Be((PLAYER_ID, minePosition));
        (await RowOfAsync(theirs)).Should().Be((SECOND_PLAYER, theirsPosition));
        (await GoldOfAsync(PLAYER_ID), await GoldOfAsync(SECOND_PLAYER)).Should().Be((1_000u, 400u));
        // the session does not write the memory's version afterwards, not even at the logout
        await _player.OnDespawnAsync();
        await _other.OnDespawnAsync();
        (await RowOfAsync(mine)).Should().Be((PLAYER_ID, minePosition));
        (await GoldOfAsync(PLAYER_ID), await GoldOfAsync(SECOND_PLAYER)).Should().Be((1_000u, 400u));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(WaitLimit);
        while (!condition()) await Task.Delay(10, timeout.Token);
    }

    [Theory]
    [InlineData(PLAYER_ID)]
    [InlineData(SECOND_PLAYER)]
    public async Task ASessionTakenByAnotherCore_AtTheLastStep_TheUnitIsRefusedWhole_BothSessionsEnd(uint takenOne)
    {
        await GetReadyToTradeAsync(gold: 1_000, otherGold: 400);
        var mine = await HoldAsync(_player, WEAPON_A);
        var theirs = await HoldAsync(_other, VNUM, 3);
        await Queue.FlushAsync();
        var (minePosition, theirsPosition) = (mine.Position, theirs.Position);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await OfferAsync(_other, theirs, 0);
        await SendAsync(_player, ExchangeAction.GoldAdd, 300);
        await SendAsync(_player, ExchangeAction.Accept);
        // another core selects the character: the database is at a later session than this core's entity
        await _db.Players.Where(x => x.Id == takenOne)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.SessionNumber, p => p.SessionNumber + 1),
                TestContext.Current.CancellationToken);

        await SendAsync(_other, ExchangeAction.Accept);
        await Queue.FlushAsync();

        Queue.StaleRefused.Should().Be(1);
        await WaitUntilAsync(() => _connection.ReceivedCalls().Any(c => c.GetMethodInfo().Name == "Close") &&
                                   _otherConnection.ReceivedCalls().Any(c => c.GetMethodInfo().Name == "Close"));
        (await RowOfAsync(mine)).Should().Be((PLAYER_ID, minePosition));
        (await RowOfAsync(theirs)).Should().Be((SECOND_PLAYER, theirsPosition));
        (await GoldOfAsync(PLAYER_ID), await GoldOfAsync(SECOND_PLAYER)).Should().Be((1_000u, 400u));
    }

    // Before the accept counts: the session of either side is no longer the live one of this core (a newer
    // selection of the character came here), so the trade ends and nothing is queued
    [Theory]
    [InlineData(PLAYER_ID)]
    [InlineData(SECOND_PLAYER)]
    public async Task AnOldSession_AtTheAccept_EndsTheTrade_NothingIsQueued(uint replaced)
    {
        await GetReadyToTradeAsync(gold: 10);
        var mine = await HoldAsync(_player, WEAPON_A);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        var committed = Queue.Committed;
        await Queue.FlushAsync();
        using var newer = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = replaced, Name = replaced == PLAYER_ID ? "Dropper" : "Other", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>(), 5L);
        Queue.IsInPlay(replaced).Should().BeTrue();

        await SendAsync(_other, ExchangeAction.Accept);
        await SendAsync(_player, ExchangeAction.Accept);

        TradeIsOver();
        mine.PlayerId.Should().Be(PLAYER_ID);
        (await RowOfAsync(mine)).Owner.Should().Be(PLAYER_ID);
        Queue.StaleRefused.Should().Be(0, "it never reached the queue");
    }

    // The queue stops (the shutdown) while the window is open: the trade does not start its last step
    [Fact]
    public async Task TheQueueStopped_TheTradeIsNotDone()
    {
        await GetReadyToTradeAsync();
        var mine = await HoldAsync(_player, WEAPON_A);
        await Queue.FlushAsync();
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);

        await Queue.StopAsync(CancellationToken.None);
        await BothAcceptAsync();

        TradeIsOver();
        mine.PlayerId.Should().Be(PLAYER_ID);
    }

    // The unit carries a row of each character: the one who only gives is checked by the database like the other
    [Fact]
    public async Task TheUnit_HasTheRowOfEachCharacter_AlsoTheOneThatOnlyGivesOrOnlyReceives()
    {
        await GetReadyToTradeAsync();
        var gift = await HoldAsync(_player, WEAPON_A);
        await Queue.FlushAsync();
        await StartTradeAsync();
        await OfferAsync(_player, gift, 0);
        // the giver's session is old in the database; the receiver's is current: the unit has to be refused
        await _db.Players.Where(x => x.Id == PLAYER_ID)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.SessionNumber, p => p.SessionNumber + 1),
                TestContext.Current.CancellationToken);

        await BothAcceptAsync();
        await Queue.FlushAsync();

        Queue.StaleRefused.Should().Be(1, "the giver changes no gold, but its row is in the unit");
        (await RowOfAsync(gift)).Owner.Should().Be(PLAYER_ID);
    }

    // The trade is one step: nobody sees a half-done one, and no I/O happens in it
    [Fact]
    public async Task TheLastStep_DoesNotAwait_AllIsDoneWhenTheSecondAcceptReturns()
    {
        await GetReadyToTradeAsync(gold: 10);
        var mine = await HoldAsync(_player, WEAPON_A);
        await Queue.FlushAsync();
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await SendAsync(_player, ExchangeAction.Accept);

        var done = SendAsync(_other, ExchangeAction.Accept); // before the queue writes anything

        done.IsCompleted.Should().BeTrue("the handler is synchronous: there is no await between check and change");
        mine.PlayerId.Should().Be(SECOND_PLAYER);
        _player.Inventory.Items.Should().NotContain(mine);
        _other.Inventory.Items.Should().Contain(mine);
        await done;
    }

    // ---- property: whatever is done, nothing is created or lost

    private abstract record TradeOp;
    private sealed record TStart(bool First) : TradeOp;
    private sealed record TOffer(bool First, int Item, byte Slot) : TradeOp;
    private sealed record TRemove(bool First, byte Slot) : TradeOp;
    private sealed record TGold(bool First, uint Amount) : TradeOp;
    private sealed record TAccept(bool First) : TradeOp;
    private sealed record TBothAccept(bool First) : TradeOp; // one right after the other: loose accepts seldom meet
    private sealed record TCancel(bool First) : TradeOp;
    private sealed record TFar : TradeOp;
    private sealed record TCrash : TradeOp; // the connection of one side closes: the session ends
    private sealed record TDatabaseFails : TradeOp;
    private sealed record TFlush : TradeOp;

    private static Gen<TradeOp> TradeOps => Gen.Frequency<TradeOp>(
        (4, Gen.Bool.Select(x => (TradeOp)new TStart(x))),
        (8, Gen.Select(Gen.Bool, Gen.Int[0, 5], Gen.Byte[0, 12], (f, i, s) => (TradeOp)new TOffer(f, i, s))),
        (3, Gen.Select(Gen.Bool, Gen.Byte[0, 12], (f, s) => (TradeOp)new TRemove(f, s))),
        (4, Gen.Select(Gen.Bool, Gen.UInt[0, 1_500], (f, a) => (TradeOp)new TGold(f, a))),
        (9, Gen.Bool.Select(x => (TradeOp)new TAccept(x))),
        (6, Gen.Bool.Select(x => (TradeOp)new TBothAccept(x))),
        (3, Gen.Bool.Select(x => (TradeOp)new TCancel(x))),
        (1, Gen.Const<TradeOp>(new TFar())),
        (1, Gen.Const<TradeOp>(new TCrash())),
        (1, Gen.Const<TradeOp>(new TDatabaseFails())),
        (2, Gen.Const<TradeOp>(new TFlush())));

    // A failure prints the CsCheck seed and the smallest sequence; replay with CsCheck_Seed=...
    [Fact]
    public async Task Trades_RandomSequences_NothingCreatedOrLost()
    {
        await TradeOps.Array[1, 30].SampleAsync(RunTradesAsync,
            writeLine: TestContext.Current.TestOutputHelper!.WriteLine, iter: 60, threads: 1,
            print: ops => string.Join(" ", ops.Select(x => x.ToString())));
        TestContext.Current.TestOutputHelper!.WriteLine($"trades done: {_tradesDone}");
        _tradesDone.Should().BeGreaterThan(0, "the sequences have to reach the last step now and then");
    }

    private int _tradesDone;

    private async Task RunTradesAsync(TradeOp[] ops)
    {
        const uint start = 1_000;
        await StopFailingAsync();
        await Queue.FlushAsync();
        Queue.ForgetDeadLetter(PLAYER_ID, long.MaxValue); // a new login of each, as after a dead letter
        Queue.ForgetDeadLetter(SECOND_PLAYER, long.MaxValue);
        if (!await _db.Players.AnyAsync(x => x.Id == SECOND_PLAYER, TestContext.Current.CancellationToken))
        {
            await AddPlayerRowAsync(SECOND_PLAYER, "Other");
        }

        await _db.Items.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await _db.Players.Where(x => x.Id == PLAYER_ID || x.Id == SECOND_PLAYER)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.Gold, start), TestContext.Current.CancellationToken);
        TradeProtos();
        var connections = new[] { Substitute.For<IGameConnection>(), Substitute.For<IGameConnection>() };
        var players = new PlayerEntity[2];
        var map = Substitute.For<IMap>();
        for (var n = 0; n < 2; n++)
        {
            connections[n].Server.Clock.Returns(_clock);
            players[n] = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
                new PlayerData { Id = n == 0 ? PLAYER_ID : SECOND_PLAYER, Name = n == 0 ? "A" : "B", Empire = EEmpire.CHUNJO, Gold = start },
                connections[n]);
            connections[n].Player.Returns(players[n]);
            players[n].Map = map;
            map.GetEntity(players[n].Vid).Returns(players[n]);
            players[n].PositionX = 100 + n * 300;
            players[n].PositionY = 100;
        }

        var all = new List<ItemInstance>();
        foreach (var player in players)
        {
            foreach (var (vnum, count) in new (uint, byte)[] { (VNUM, 5), (THREE, 1), (WEAPON_A, 1), (VNUM, 9), (BOUND, 1), (WEAPON_B, 1) })
            {
                all.Add(await HoldAsync(player, vnum, count));
            }
        }

        await Queue.FlushAsync();
        var failed = Queue.DeadLettered + Queue.StaleRefused;
        var mine = new[] { all.Take(6).ToArray(), all.Skip(6).ToArray() };
        try
        {
            foreach (var op in ops)
            {
                await ApplyTradeOpAsync(op, players, connections, mine);
                if (op is TAccept or TBothAccept && players[0].Trade is null && all.Any(x => x.PlayerId != (all.IndexOf(x) < 6 ? PLAYER_ID : SECOND_PLAYER)))
                {
                    _tradesDone++;
                }

                // memory: every item in exactly one bag, and the yang is the same
                players.SelectMany(x => x.Inventory.Items).Should().BeEquivalentTo(all, o => o.Using<ItemInstance>(c =>
                    c.Subject.Should().BeSameAs(c.Expectation)).WhenTypeIs<ItemInstance>());
                players.Sum(x => (long)x.Player.Gold).Should().Be(2 * start);
                all.Should().OnlyContain(x => players.Count(p => p.Inventory.Items.Contains(x)) == 1);
                all.Should().OnlyContain(x => players.Any(p => p.Player.Id == x.PlayerId && p.Inventory.Items.Contains(x)));
            }
        }
        finally
        {
            await StopFailingAsync();
        }

        await Queue.FlushAsync();
        // the database: every item once, with an owner; the yang is the same
        var rows = await _db.Items.AsNoTracking().Select(x => new { x.Id, x.PlayerId, x.Position }).ToListAsync(TestContext.Current.CancellationToken);
        rows.Select(x => x.Id).Should().BeEquivalentTo(all.Select(x => x.Id));
        rows.Should().OnlyContain(x => x.PlayerId == PLAYER_ID || x.PlayerId == SECOND_PLAYER);
        var gold = await _db.Players.AsNoTracking().Where(x => x.Id == PLAYER_ID || x.Id == SECOND_PLAYER)
            .SumAsync(x => (long)x.Gold, TestContext.Current.CancellationToken);
        gold.Should().Be(2 * start);
        // when nothing was refused, the database is the memory
        if (Queue.DeadLettered + Queue.StaleRefused == failed)
        {
            rows.Should().OnlyContain(r => all.Single(x => x.Id == r.Id).PlayerId == r.PlayerId &&
                                           all.Single(x => x.Id == r.Id).Position == r.Position);
            (await GoldOfAsync(PLAYER_ID)).Should().Be(players[0].Player.Gold);
            (await GoldOfAsync(SECOND_PLAYER)).Should().Be(players[1].Player.Gold);
        }

        foreach (var player in players) player.Dispose();
    }

    private async Task ApplyTradeOpAsync(TradeOp op, PlayerEntity[] players, IGameConnection[] connections,
        ItemInstance[][] originals)
    {
        PlayerEntity P(bool first) => first ? players[0] : players[1];
        switch (op)
        {
            case TStart o:
                _time.Advance(TimeSpan.FromSeconds(1.1)); // past the opening rate
                await SendAsync(P(o.First), ExchangeAction.Start, P(!o.First).Vid);
                break;
            case TOffer o:
                var item = originals[o.First ? 0 : 1][o.Item];
                await SendAsync(P(o.First), ExchangeAction.ItemAdd, slot: o.Slot, cell: (ushort)item.Position);
                break;
            case TRemove o: await SendAsync(P(o.First), ExchangeAction.ItemDel, o.Slot); break;
            case TGold o: await SendAsync(P(o.First), ExchangeAction.GoldAdd, o.Amount); break;
            case TAccept o: await SendAsync(P(o.First), ExchangeAction.Accept); break;
            case TBothAccept o:
                await SendAsync(P(o.First), ExchangeAction.Accept);
                await SendAsync(P(!o.First), ExchangeAction.Accept);
                break;
            case TCancel o: await SendAsync(P(o.First), ExchangeAction.Cancel); break;
            case TFar:
                players[1].PositionX = 5_000;
                players[0].Trade?.CheckDistance(players[0]);
                players[1].PositionX = 400;
                break;
            case TCrash:
                await players[1].OnDespawnAsync();
                break;
            case TDatabaseFails: await FailOnAsync(FAIL_UPDATE); break;
            case TFlush:
                await StopFailingAsync();
                await Queue.FlushAsync();
                break;
        }
    }

    // ---- items with a write in flight, the ambient unit, the opening rate, the yang limit

    [Fact]
    public async Task AnItemBeingUsed_IsNotOffered()
    {
        await GetReadyToTradeAsync();
        var item = await HoldAsync(_player);
        await Queue.FlushAsync();
        await StartTradeAsync();
        var hold = HoldWrites("DELETE", "Items");
        var use = _player.UseOneAsync(item);
        await ReachedAsync(hold);

        await OfferAsync(_player, item, 0);

        RepliesOf(_connection).Should().NotContain(r => r.Event == ExchangeEvent.ItemAdd);
        ChatsOf(_connection).Should().Contain("Este item está em uso e não pode ser trocado agora.");
        hold.Gate.Set();
        await use;
    }

    [Fact]
    public async Task AWriteStartedAfterTheOffer_CancelsTheTrade_AtTheLastStep()
    {
        await GetReadyToTradeAsync();
        var mine = await HoldAsync(_player, WEAPON_A);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await SendAsync(_player, ExchangeAction.Accept);
        _player.Bag.Mark(mine); // a write of this item that nothing in the window can start (a place, a quest) is in flight

        await SendAsync(_other, ExchangeAction.Accept);

        TradeIsOver();
        mine.PlayerId.Should().Be(PLAYER_ID);
        _other.Inventory.Items.Should().BeEmpty();
        _player.Bag.Unmark(mine);
    }

    // The unit of a trade is its own: a unit open in the flow of the caller does not take it along
    [Fact]
    public async Task TheTradeUnit_IsNotJoinedToAnAmbientUnit()
    {
        await GetReadyToTradeAsync();
        var mine = await HoldAsync(_player, WEAPON_A);
        await Queue.FlushAsync();
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await SendAsync(_player, ExchangeAction.Accept);

        using (_player.BeginWriteUnit())
        {
            await SendAsync(_other, ExchangeAction.Accept);
            (await RowOfAsync(mine)).Owner.Should().Be(SECOND_PLAYER, "committed although the ambient unit is still open");
        }
    }

    [Fact]
    public async Task OpeningTrades_AtMostOneASecond_ByTheSamePlayer()
    {
        await GetReadyToTradeAsync();
        await StartTradeAsync();
        await SendAsync(_player, ExchangeAction.Cancel);

        await SendAsync(_player, ExchangeAction.Start, _other.Vid);

        _player.Trade.Should().BeNull();
        ChatsOf(_connection).Should().Contain("Espera um segundo antes de abrir outra troca.");
        _time.Advance(TimeSpan.FromSeconds(1.1));
        await StartTradeAsync();
    }

    [Fact]
    public async Task Yang_OnlyWhoEndsWithMoreThanTheyHadIsRefused_AtTheLimit()
    {
        await GetReadyToTradeAsync(gold: 2_000_000_000, otherGold: 100);
        var mine = await HoldAsync(_player, WEAPON_A);
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await SendAsync(_other, ExchangeAction.GoldAdd, 50); // the one at the limit would end with more
        RepliesOf(_other.Connection).Should().NotContain(r => r.Event == ExchangeEvent.GoldAdd);
        await SendAsync(_player, ExchangeAction.GoldAdd, 10); // gives: ends with less than they had

        await BothAcceptAsync();

        TradeIsOver();
        (_player.Player.Gold, _other.Player.Gold).Should().Be((1_999_999_990u, 110u));
        mine.PlayerId.Should().Be(SECOND_PLAYER);
    }

    // What came in is not spent until the database has decided: a refused unit would leave it twice
    [Fact]
    public async Task WhatCameIn_IsNotDroppedOrGivenAway_UntilTheWriteIsDecided()
    {
        await GetReadyToTradeAsync(gold: 100, otherGold: 5);
        var mine = await HoldAsync(_player, WEAPON_A);
        await Queue.FlushAsync();
        await StartTradeAsync();
        await OfferAsync(_player, mine, 0);
        await SendAsync(_player, ExchangeAction.GoldAdd, 100);
        await SendAsync(_player, ExchangeAction.Accept);
        var hold = HoldWrites("UPDATE", "Items");
        await SendAsync(_other, ExchangeAction.Accept);
        await ReachedAsync(hold);

        _other.IsHeld(mine).Should().BeTrue();
        await _other.DropItemAsync(mine, 0);
        await _other.DropGoldAsync(105);
        _other.Inventory.Items.Should().Contain(mine);
        _other.Player.Gold.Should().Be(105);
        ChatsOf(_otherConnection).Should().Contain("A troca ainda está a ser guardada. Tenta outra vez daqui a pouco.");

        hold.Gate.Set();
        using var limit = new CancellationTokenSource(WaitLimit);
        while (_other.IsHeld(mine) || _other.PendingTrades > 0) await Task.Delay(5, limit.Token);
        (await RowOfAsync(mine)).Owner.Should().Be(SECOND_PLAYER);
    }
}
