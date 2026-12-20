using System.Diagnostics.CodeAnalysis;
using AwesomeAssertions;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S1-82: allocation guard for the tick (CLAUDE.md rule 5), the World_Tick benchmark's world, without
/// BenchmarkDotNet. No dice in what is measured: the mobs' random walk made the count of moves and of new quad tree
/// nodes vary from run to run (26-42 KB for the same 50 000 ticks), and the guard failed now and then in the full
/// suite. Each case is exact instead: idle ticks allocate nothing; a mob move allocates its CharacterMoveOut (40 B,
/// shared by every player in view; the connection queues the object, so it cannot be reused) and nothing else
/// (up to a rare one-off of a few KB in the full suite, see below).
/// </summary>
public class TickAllocationTests
{
    [Fact]
    public void IdleTicksAllocateNothing()
    {
        using var world = new TickWorld(mobs: 1000, players: 10);
        // a mob takes its first random step 10-20 s after it spawns: 1 s of warm-up and 7 s measured stay before
        for (var i = 0; i < 5_000; i++) world.Tick();

        var sentBefore = world.Connections[0].Sent;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 35_000; i++) world.Tick();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        (world.Connections[0].Sent - sentBefore).Should().Be(0, "no mob may move yet, or this measures moves");
        allocated.Should().Be(0, "a tick where nothing moves allocates nothing, for any number of entities");
    }

    /// <summary>
    /// F2-05: the once-a-second check of the items with a duration (a worn costume and bag items, some timed, none
    /// expired yet) allocates nothing. The items are in memory only (TickWorld has no player rows) and their clocks
    /// already started, so nothing is written; one expiring at the end shows the check was running.
    /// </summary>
    [Fact]
    public async Task ExpiryCheckAllocatesNothing()
    {
        const uint TIMED = 41002, PLAIN = 27001;
        using var world = new TickWorld(mobs: 0, players: 10, items: new Protos(
            new ItemData
            {
                Id = TIMED, Size = 1, Type = (byte)EItemType.COSTUME, Values = [0, 0, 0, 0, 0, 0],
                Limits = [new ItemLimitData { Type = (byte)ELimitType.LEVEL, Value = 1 }, new ItemLimitData
                {
                    Type = (byte)ELimitType.REAL_TIME, Value = 86400,
                }],
            },
            new ItemData { Id = PLAIN, Size = 1 }));
        ItemInstance Item(uint vnum, uint position) => new()
        {
            Id = Guid.NewGuid(), ItemId = vnum, Count = 1, Window = WindowType.INVENTORY, Position = position,
            Sockets = [int.MaxValue, 0, 0], // its end, far away
        };
        foreach (var player in world.Players)
        {
            var bag = (Inventory)player.Inventory;
            for (var i = 0u; i < 20; i++) bag.PutBack(Item(i % 2 == 0 ? TIMED : PLAIN, i)).Should().BeTrue();
            bag.SetEquipment(Item(TIMED, (uint)(bag.Size + (long)EquipmentSlot.COSTUME)),
                (ushort)(bag.Size + (long)EquipmentSlot.COSTUME));
        }

        for (var i = 0; i < 10_000; i++) world.Tick(); // 2 s of warm-up: the JIT

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 35_000; i++) world.Tick(); // 7 s: 7 checks of 21 items for each player
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        allocated.Should().Be(0, "the expiry check reads the items and their protos only");
        var player0 = world.Players[0];
        var costume = player0.Inventory.EquipmentWindow.Costume!;
        costume.Sockets[0] = 1;
        for (var i = 0; i < 5_000; i++) world.Tick();
#pragma warning disable VSTHRD003 // the delete the ticks above started
        await player0.ExpiryInFlight;
#pragma warning restore VSTHRD003
        world.Tick();
        player0.Inventory.EquipmentWindow.Costume.Should().BeNull("the check was running");
    }

    /// <summary>The protos from a dictionary: a substitute would allocate on every call</summary>
    private sealed class Protos(params ItemData[] protos) : IItemManager
    {
        private readonly Dictionary<uint, ItemData> _byId = protos.ToDictionary(p => p.Id);
        public ItemData? GetItem(uint id) => _byId.GetValueOrDefault(id);

        public bool TryGetItem(uint id, [NotNullWhen(true)] out ItemData? itemData) =>
            _byId.TryGetValue(id, out itemData);

        public ItemData? GetItemByName(ReadOnlySpan<char> name) => null;
        public Task LoadAsync(CancellationToken token = default) => Task.CompletedTask;
        public ItemInstance CreateItem(ItemData proto, byte count = 1) => new() { ItemId = proto.Id, Count = count };
    }

    [Fact]
    public void MobMoveAllocatesOnlyItsPacket()
    {
        const int MOVES = 2_000;
        const int BYTES_PER_MOVE = 40; // the CharacterMoveOut

        using var world = new TickWorld(mobs: 1000, players: 10);
        var mob = world.AnyMonster;
        void Move(int i)
        {
            // back and forth between two points, by hand: the same quad tree nodes every time
            mob.Goto(50000 + (i & 1) * 100, 50000, world.Now);
            world.Tick();
        }

        for (var i = 0; i < 1_000; i++) Move(i); // warm up: the JIT, and the lists grow to their size

        var sentBefore = world.Connections[0].Sent;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < MOVES; i++) Move(i);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        (world.Connections[0].Sent - sentBefore).Should().Be(MOVES, "every move reaches the players in view");
        // ponytail: 4 KB of slack for a one-off seen 1 run in 5 in the full suite (+1600 B, every move still 40 B
        // when measured one by one, source not found); a real per-move regression is >= 24 B x 2000 = 48 KB
        allocated.Should().BeInRange((long)MOVES * BYTES_PER_MOVE, (long)MOVES * BYTES_PER_MOVE + 4096,
            $"{MOVES} mob moves allocated {allocated} B ({(double)allocated / MOVES:F1} B per move)");
    }
}
