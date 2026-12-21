using System.Diagnostics.CodeAnalysis;
using System.Runtime;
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
/// shared by every player in view; the connection queues the object, so it cannot be reused) and nothing else.
/// Each count is taken with no GC in between (<see cref="AllocatedWithoutGc"/>).
/// </summary>
[Collection(nameof(TickAllocationTests))]
public class TickAllocationTests
{
    private const long NO_GC_BUDGET = 256 * 1024 * 1024; // what the whole process may allocate while one count runs

    /// <summary>
    /// Bytes <paramref name="run"/> allocates on this thread, counted inside a no GC region. S1-101: a background GC
    /// running beside the count (the full suite's other tests fill gen2) made GetAllocatedBytesForCurrentThread add
    /// a few KB to the same 2000 mob moves (91-105 KB instead of 80 000 B with background GCs forced beside it;
    /// blocking GCs, even 400 per count, add nothing). Starting the region waits for a background GC in progress,
    /// and none starts inside it. If the other tests allocate past the budget a GC ends the region: counted again.
    /// </summary>
    internal static long AllocatedWithoutGc(Action run, int attempts = 5)
    {
        for (var attempt = 1;; attempt++)
        {
            var started = GC.TryStartNoGCRegion(NO_GC_BUDGET);
            long allocated;
            bool held;
            try
            {
                var before = GC.GetAllocatedBytesForCurrentThread();
                run();
                allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            }
            finally
            {
                // also when run throws: a region left open makes every later TryStartNoGCRegion throw
                held = EndRegion() && started;
            }

            if (held)
            {
                return allocated;
            }

            if (attempt == attempts)
            {
                throw new InvalidOperationException($"a GC came in all {attempts} counts: no exact count");
            }
        }
    }

    /// <summary>
    /// Ends the region; false if a GC ended it first. Checking the latency mode before is not enough: a GC.Collect
    /// of another test or the budget running out can end it between the check and EndNoGCRegion, which then throws.
    /// </summary>
    private static bool EndRegion()
    {
        if (GCSettings.LatencyMode != GCLatencyMode.NoGCRegion)
        {
            return false;
        }

        try
        {
            GC.EndNoGCRegion();
            return true;
        }
        catch (InvalidOperationException)
        {
            return false; // ended by a GC since the check: lost
        }
    }

    [Fact]
    public void IdleTicksAllocateNothing()
    {
        using var world = new TickWorld(mobs: 1000, players: 10);
        // a mob takes its first random step 10-20 s after it spawns: the counts below stay before it
        // 1 s of warm-up, then 0.5 s measured, counted again up to 8 times: 5 s at most, still before the first step.
        // 0.5 s holds the work of every tick only (1000 mobs, 10 players): the once-a-second work (the expiry check,
        // the snapshot) is not in it; the expiry check is counted by ExpiryCheckAllocatesNothing (7 s)
        for (var i = 0; i < 5_000; i++) world.Tick();

        var sentBefore = world.Connections[0].Sent;
        var allocated = AllocatedWithoutGc(() =>
        {
            for (var i = 0; i < 2_500; i++) world.Tick();
        }, attempts: 8);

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

        var allocated = AllocatedWithoutGc(() =>
        {
            for (var i = 0; i < 35_000; i++) world.Tick(); // 7 s: 7 checks of 21 items for each player
        });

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
    internal sealed class Protos(params ItemData[] protos) : IItemManager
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

        var sent = 0;
        var allocated = AllocatedWithoutGc(() =>
        {
            var sentBefore = world.Connections[0].Sent;
            for (var i = 0; i < MOVES; i++) Move(i);
            sent = world.Connections[0].Sent - sentBefore;
        });

        sent.Should().Be(MOVES, "every move reaches the players in view");
        allocated.Should().Be((long)MOVES * BYTES_PER_MOVE,
            $"{MOVES} mob moves allocated {allocated} B ({(double)allocated / MOVES:F1} B per move)");
    }
}

/// <summary>
/// The counts run alone: the other tests allocating beside them fill the no GC budget and call GC.Collect, so
/// counts were taken again more often, and the process grew while they ran
/// </summary>
[CollectionDefinition(nameof(TickAllocationTests), DisableParallelization = true)]
public sealed class TickAllocationCollection;
