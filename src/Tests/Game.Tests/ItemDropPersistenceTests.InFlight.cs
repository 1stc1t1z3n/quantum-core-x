using System.Data.Common;
using AwesomeAssertions;
using CsCheck;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using Xunit;

#pragma warning disable CA2025 // every flow is done before the player is disposed

namespace Game.Tests;

/// <summary>
/// An item with a write in flight (its commit is awaited) stays where it is: the other flows of the same player
/// that do not wait for it (a quest, a GM, the expiry) cannot drop, move, sell, destroy or take it meanwhile.
/// </summary>
public partial class ItemDropPersistenceTests
{
    private const uint SELLABLE = 27020;

    private sealed class Hold
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ManualResetEventSlim Gate { get; } = new();
        public bool Fail { get; init; }
    }

    /// <summary>The first matching write waits (on the queue's thread) until <see cref="Hold.Gate"/> is set</summary>
    private Hold HoldWrites(string statement, string table, bool fail = false)
    {
        var hold = new Hold { Fail = fail };
        var matches = WriteFailures.Matches(statement, table);
        _writeFailures.When((DbCommand command) =>
        {
            if (!matches(command)) return false;
            hold.Started.TrySetResult();
            hold.Gate.Wait(WaitLimit);
            return hold.Fail;
        });
        return hold;
    }

    private static async Task ReachedAsync(Hold hold) =>
        await hold.Started.Task.WaitAsync(WaitLimit, TestContext.Current.CancellationToken);

    private async Task<ItemInstance> HeldItemAsync(uint vnum = VNUM, byte count = 1)
    {
        var item = new ItemInstance { ItemId = vnum, Count = count };
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        await Queue.FlushAsync();
        return item;
    }

    private static Task MoveAsync(PlayerEntity player, ItemInstance item, ushort to) =>
        new ItemMoveHandler(NullLogger<ItemMoveHandler>.Instance).ExecuteAsync(new GamePacketContext<ItemMove>(
            new ItemMove
            {
                FromWindow = WindowType.INVENTORY, FromPosition = (ushort)item.Position,
                ToWindow = WindowType.INVENTORY, ToPosition = to, Count = item.Count,
            }, player.Connection), TestContext.Current.CancellationToken);

    [Fact]
    public async Task UseInFlight_TheItemIsNotDropped_NotOnTheGround()
    {
        var map = NewMap();
        _player.Map = map;
        var item = await HeldItemAsync();
        var hold = HoldWrites("DELETE", "Items");
        var use = _player.UseOneAsync(item);
        await ReachedAsync(hold);

        await _player.DropItemAsync(item, 0);
        hold.Gate.Set();
        await use;

        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().BeEmpty();
        _player.Inventory.Items.Should().NotContain(item);
        (await RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task UseInFlight_TheItemIsNotMoved()
    {
        var item = await HeldItemAsync();
        var from = (ushort)item.Position;
        var hold = HoldWrites("DELETE", "Items");
        var use = _player.UseOneAsync(item);
        await ReachedAsync(hold);

        await MoveAsync(_player, item, (ushort)(from + 7));

        item.Position.Should().Be(from);
        _player.Inventory.GetItem(from).Should().BeSameAs(item);
        hold.Gate.Set();
        await use;
        _player.Inventory.GetItem(from).Should().BeNull();
        _player.Inventory.GetItem((ushort)(from + 7)).Should().BeNull();
        (await RowsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task UseInFlight_TheItemIsNotSold_NorDestroyed()
    {
        _itemManager.GetItem(SELLABLE).Returns(new ItemData { Id = SELLABLE, Size = 1, SellPrice = 1_000_000 });
        var item = await HeldItemAsync(SELLABLE);
        var (shop, _) = OpenShopAtNpc();
        var gold = _player.GetPoint(EPoint.GOLD);
        var hold = HoldWrites("DELETE", "Items");
        var use = _player.UseOneAsync(item);
        await ReachedAsync(hold);

        await shop.SellAsync(_player, (byte)item.Position);
        await new ItemDestroyHandler().ExecuteAsync(new GamePacketContext<ItemDestroy>(
            new ItemDestroy { Window = WindowType.INVENTORY, Position = (ushort)item.Position }, _connection),
            TestContext.Current.CancellationToken);

        _player.GetPoint(EPoint.GOLD).Should().Be(gold, "what is being used up is not sold");
        hold.Gate.Set();
        await use;
        _player.GetPoint(EPoint.GOLD).Should().Be(gold);
    }

    [Fact]
    public async Task PlacePending_TheItemIsNotMoved_ItEndsWhereTheDatabaseHasIt()
    {
        var item = new ItemInstance { ItemId = VNUM, Count = 1 };
        var hold = HoldWrites("INSERT", "Items");
        var place = _player.Inventory.PlaceItemAsync(item);
        await ReachedAsync(hold);
        var at = (ushort)item.Position;

        await MoveAsync(_player, item, (ushort)(at + 7));

        item.Position.Should().Be(at);
        hold.Gate.Set();
        (await place).Should().BeTrue();
        _player.Inventory.Items.Should().ContainSingle().Which.Should().BeSameAs(item);
        _player.Inventory.GetItem(at).Should().BeSameAs(item);
        (await RowsAsync()).Should().ContainSingle().Which.Position.Should().Be(at);
    }

    [Fact]
    public async Task RefusedUse_ReleasesTheItem()
    {
        var item = await HeldItemAsync(count: 3);
        await FailOnAsync(FAIL_UPDATE);

        var use = () => _player.UseOneAsync(item);

        await use.Should().ThrowAsync<DeadLetterException>();
        item.Count.Should().Be(3);
        _player.IsHeld(item).Should().BeFalse("the write was decided");
    }

    [Fact]
    public async Task RefusedPlace_ReleasesTheItem_AndTakesOnlyItsOwnCell()
    {
        var item = new ItemInstance { ItemId = VNUM, Count = 1 };
        await FailOnAsync("INSERT Items");

        var place = () => _player.Inventory.PlaceItemAsync(item);

        await place.Should().ThrowAsync<DeadLetterException>();
        _player.Inventory.Items.Should().BeEmpty();
        _player.Inventory.GetItem(0).Should().BeNull();
        _player.IsHeld(item).Should().BeFalse();
    }

    [Fact]
    public async Task DropInFlight_ASecondDropOfTheSameItem_IsRefused()
    {
        var map = NewMap();
        _player.Map = map;
        var item = await HeldItemAsync();
        var hold = HoldWrites("DELETE", "Items");
        var first = _player.DropItemAsync(item, 0);
        await ReachedAsync(hold);

        await _player.DropItemAsync(item, 0);
        hold.Gate.Set();
        await first;

        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().ContainSingle();
    }

    // a swap of two worn items is one write unit: the items stay held until it is decided, not only while the
    // moves inside it run (they return at once there)
    [Fact]
    public async Task SwapInFlight_BothItemsStayWhereTheyAre()
    {
        var map = NewMap();
        _player.Map = map;
        var worn = await GiveAsync(WEAPON_A);
        await UseAsync(worn);
        var other = await GiveAsync(WEAPON_B);
        await Queue.FlushAsync();
        var hold = HoldWrites("UPDATE", "Items");
        var swap = UseAsync(other);
        await ReachedAsync(hold);

        _player.IsHeld(worn).Should().BeTrue();
        _player.IsHeld(other).Should().BeTrue();
        await _player.DropItemAsync(worn, 0);
        hold.Gate.Set();
        await swap;

        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().BeEmpty();
        _player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(other);
        _player.IsHeld(worn).Should().BeFalse();
        _player.IsHeld(other).Should().BeFalse();
    }

    [Fact]
    public async Task SwapRefused_ReleasesBothItems()
    {
        var worn = await GiveAsync(WEAPON_A);
        await UseAsync(worn);
        var other = await GiveAsync(WEAPON_B);
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(other)).Should().ThrowAsync<DeadLetterException>();

        _player.IsHeld(worn).Should().BeFalse();
        _player.IsHeld(other).Should().BeFalse();
    }

    // a purchase is one unit too: the item is held while the cache step after the place is awaited
    [Fact]
    public async Task BuyInFlight_TheBoughtItemIsNotDropped_AndIsReleasedAfter()
    {
        var map = NewMap();
        var (shop, npc) = OpenShopAtNpc();
        _player.Map = map;
        npc.Map.Returns(map);
        _player.SetPoint(EPoint.GOLD, 100);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable VSTHRD003 // the task of this test, to hold the cache delete
        // every delete once the item is in the bag: the write-behind deletes too, in no fixed order with the purchase
        _serverCache.HoldDel = _ => _player.Inventory.Items.Count > 0 ? release.Task : Task.CompletedTask;
#pragma warning restore VSTHRD003
        var buy = shop.BuyAsync(_player, 0, 1);
        using var limit = new CancellationTokenSource(WaitLimit);
        while (_player.Inventory.Items.Count == 0) await Task.Delay(5, limit.Token); // in the bag, the cache step is held
        var bought = _player.Inventory.Items.Single();

        _player.IsHeld(bought).Should().BeTrue();
        await _player.DropItemAsync(bought, 0);
        release.SetResult();
        await buy;

        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().BeEmpty();
        _player.Inventory.Items.Should().ContainSingle().Which.Should().BeSameAs(bought);
        _player.IsHeld(bought).Should().BeFalse();
    }

    // a refused buy releases the item too (the unit is refused when it is closed: nothing is held meanwhile)
    [Fact]
    public async Task BuyRefusedByTheDatabase_ReleasesTheItem()
    {
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 100);
        await FailOnAsync("INSERT Items");

        try
        {
            await shop.BuyAsync(_player, 0, 1);
        }
        catch (DeadLetterException)
        {
        }

        _player.Inventory.Items.Where(_player.IsHeld).Should().BeEmpty();
    }

    // ---- property: use, drop, move, sell and destroy started without waiting for each other

    private abstract record FlightOp;
    private sealed record FUse(int Item) : FlightOp;
    private sealed record FDrop(int Item, byte Count) : FlightOp;
    private sealed record FMove(int Item, int To) : FlightOp;
    private sealed record FSell(int Item) : FlightOp;
    private sealed record FDestroy(int Item) : FlightOp;
    private sealed record FGive(byte Count) : FlightOp; // a GM puts an item in the bag meanwhile

    private static Gen<FlightOp> FlightOps => Gen.Frequency<FlightOp>(
        (3, Gen.Int[0, 5].Select(x => (FlightOp)new FUse(x))),
        (3, Gen.Select(Gen.Int[0, 5], Gen.Byte[0, 3], (i, c) => (FlightOp)new FDrop(i, c))),
        (3, Gen.Select(Gen.Int[0, 5], Gen.Int[0, 30], (i, t) => (FlightOp)new FMove(i, t))),
        (2, Gen.Int[0, 5].Select(x => (FlightOp)new FSell(x))),
        (2, Gen.Int[0, 5].Select(x => (FlightOp)new FDestroy(x))),
        (1, Gen.Byte[1, 3].Select(x => (FlightOp)new FGive(x))));

    [Fact]
    public Task Flows_StartedWithoutWaiting_NothingTwice_DatabaseIsMemory() =>
        Gen.Select(FlightOps.Array[1, 12], Gen.Bool).SampleAsync(t => RunFlightsAsync(t.Item1, t.Item2),
            writeLine: TestContext.Current.TestOutputHelper!.WriteLine, iter: 60, threads: 1,
            print: t => string.Join(" ", t.Item1.Select(x => x.ToString())) + (t.Item2 ? " (slow commits)" : ""));

    private async Task RunFlightsAsync(FlightOp[] ops, bool slow)
    {
        await StopFailingAsync();
        await Queue.FlushAsync();
        Queue.ForgetDeadLetter(PLAYER_ID, long.MaxValue);
        await _db.Items.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        _itemManager.GetItem(SELLABLE).Returns(new ItemData { Id = SELLABLE, Size = 1, SellPrice = 100 });
        var connection = Substitute.For<IGameConnection>();
        connection.Server.Clock.Returns(_clock);
        using var player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO }, connection);
        connection.Player.Returns(player);
        var map = NewMap();
        var npc = Substitute.For<IEntity>();
        player.Map = Substitute.For<IMap>();
        player.Map.GetEntity(77).Returns(npc);
        var shop = new Shop(_itemManager, NullLogger.Instance);
        shop.Open(player, 77);
        player.Map = map;
        npc.Map.Returns(map);

        var items = new List<ItemInstance>();
        for (var n = 0; n < 6; n++)
        {
            var item = new ItemInstance { ItemId = n % 2 == 0 ? VNUM : SELLABLE, Count = (byte)(1 + n % 3) };
            (await player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
            items.Add(item);
        }

        await Queue.FlushAsync();
        Hold? hold = slow ? HoldWrites("DELETE", "Items") : null; // the first commits wait: the flows overlap
        var tasks = new List<Task>();
        // like the tick: what continues after an await runs one at a time
        new SerialContext().Start(() =>
        {
        foreach (var op in ops)
        {
            var item = items[(op switch { FUse o => o.Item, FDrop o => o.Item, FMove o => o.Item, FSell o => o.Item, FDestroy o => o.Item, _ => 0 }) % items.Count];
            var at = (ushort)item.Position;
            tasks.Add(SwallowAsync(op switch
            {
                // as ItemUseHandler: only an item that is there and not held
                FUse => player.IsHeld(item) || !ReferenceEquals(player.Inventory.GetItem(at), item)
                    ? Task.CompletedTask
                    : player.UseOneAsync(item),
                FDrop o => new ItemDropHandler(NullLogger<ItemDropHandler>.Instance).ExecuteAsync(
                    new GamePacketContext<ItemDrop>(new ItemDrop { Window = WindowType.INVENTORY, Position = at, Count = o.Count }, connection)),
                FMove o => MoveAsync(player, item, (ushort)o.To),
                FSell => shop.SellAsync(player, (byte)at),
                FDestroy => new ItemDestroyHandler().ExecuteAsync(new GamePacketContext<ItemDestroy>(
                    new ItemDestroy { Window = WindowType.INVENTORY, Position = at }, connection)),
                FGive o => player.Inventory.PlaceItemAsync(new ItemInstance { ItemId = VNUM, Count = o.Count }),
                _ => Task.CompletedTask,
            }));
        }
        });

        hold?.Gate.Set();
#pragma warning disable CA2025 // all the flows are done before the player is disposed
        await Task.WhenAll(tasks);
#pragma warning restore CA2025
        await StopFailingAsync();
        await Queue.FlushAsync();
        Tick(map, TimeSpan.Zero);

        var inBag = player.Inventory.Items.ToList();
        var ground = GroundItems(map);
        // nothing twice: an instance is in the bag once, and not also on the ground
        inBag.Should().OnlyHaveUniqueItems();
        ground.Select(g => g.Item).Should().OnlyHaveUniqueItems();
        ground.Select(g => g.Item).Should().NotIntersectWith(inBag);
        inBag.Select(x => x.Position).Should().OnlyHaveUniqueItems();
        // the database is the memory
        var rows = await _db.Items.AsNoTracking().ToArrayAsync(TestContext.Current.CancellationToken);
        rows.Select(r => (r.Id, r.Count, r.Position)).Should()
            .BeEquivalentTo(inBag.Select(x => (x.Id, x.Count, (uint)x.Position)), "memory: {0}; items: {1}; refusals {2}",
                string.Join(" ", inBag.Select(x => $"{items.IndexOf(x)}@{x.Position}x{x.Count}")),
                string.Join(" ", items.Select(x => $"{x.Position}/{x.Id.ToString()[..4]}")), _refusals);
        foreach (var g in ground.Where(g => g.Item.Id != Guid.Empty)) rows.Should().NotContain(r => r.Id == g.Item.Id);
    }

    private sealed class SerialContext : SynchronizationContext
    {
        private readonly object _gate = new();

        public override void Post(SendOrPostCallback d, object? state) =>
            ThreadPool.QueueUserWorkItem(_ => Start(() => d(state)));

        public override SynchronizationContext CreateCopy() => this;

        public void Start(Action action)
        {
            lock (_gate)
            {
                var previous = Current;
                SetSynchronizationContext(this);
                try
                {
                    action();
                }
                finally
                {
                    SetSynchronizationContext(previous);
                }
            }
        }
    }

    private int _refusals;

    private async Task SwallowAsync(Task task)
    {
        try
        {
#pragma warning disable VSTHRD003 // started by the caller on purpose, without waiting
            await task;
#pragma warning restore VSTHRD003
        }
        catch (Exception e) when (e is DeadLetterException or WriteBehindStoppedException)
        {
            _refusals++;
        }
    }

    // The database refuses the use of a quick potion: only what it gave is taken back, never below 1 HP
    [Fact]
    public async Task QuickPotionRefused_TakesBackOnlyWhatItGave()
    {
        var potion = await HeldItemAsync(QUICK_POTION, 3);
        _player.Player.MaxHp = 500;
        _player.Health = 1;
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(potion)).Should().ThrowAsync<DeadLetterException>();

        _player.Health.Should().Be(1);
        potion.Count.Should().Be(3);
    }

    // a potion with negative values neither heals nor hurts nor is used up
    [Theory]
    [InlineData(BAD_QUICK_POTION)]
    [InlineData(BAD_POTION)]
    public async Task PotionWithNegativeValues_DoesNothing(uint vnum)
    {
        var potion = await HeldItemAsync(vnum, 3);
        _player.Player.MaxHp = 500;
        _player.Health = 200;

        await UseAsync(potion);

        _player.Health.Should().Be(200);
        _player.HpRecovery.Should().Be(0);
        potion.Count.Should().Be(3);
    }

    // a stack that is held (a write in flight, a trade) is not drunk
    [Fact]
    public async Task HeldPotion_IsNotDrunk()
    {
        var potion = await HeldItemAsync(QUICK_POTION, 3);
        _player.Player.MaxHp = 500;
        _player.Health = 1;
        _player.Bag.Mark(potion);

        await UseAsync(potion);

        _player.Health.Should().Be(1);
        potion.Count.Should().Be(3);
        _player.Bag.Unmark(potion);
    }

    // the pool of a normal potion is gone with the life, not paid out to the one who comes back
    [Fact]
    public void Death_EmptiesThePotionPool()
    {
        _player.AddRecovery(300, 300);

        _player.Die();

        _player.HpRecovery.Should().Be(0);
        _player.SpRecovery.Should().Be(0);
    }
}
