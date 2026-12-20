using AwesomeAssertions;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S1-82: allocation guard for the tick (CLAUDE.md rule 5): the World_Tick benchmark's world, without
/// BenchmarkDotNet. What is left is ~0.6 B per tick, all of it on mob moves: one CharacterMoveOut per move (40 B,
/// shared by every player in view; the connection queues the object, so it cannot be reused) and the quad tree
/// growing where the mobs wander. Anything allocated per tick, per entity or per player in view breaks the budget.
/// </summary>
public class TickAllocationTests
{
    private const int TICKS = 50_000; // 10 s of game time: ~400 mob moves
    private const double BYTES_PER_TICK = 0.8; // measured 0.56..0.64

    [Fact]
    public void TickWithMobsAndPlayersStaysWithinItsAllocationBudget()
    {
        using var world = new TickWorld(mobs: 1000, players: 10);
        for (var i = 0; i < 20_000; i++) world.Tick(); // warm up: the JIT, and the lists grow to their size

        var movesBefore = world.Connections[0].Sent;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < TICKS; i++) world.Tick();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var moves = world.Connections[0].Sent - movesBefore; // every mob is in view of every player

        moves.Should().BeGreaterThan(100, "the mobs must move, or the budget measures an idle map");
        allocated.Should().BeLessThanOrEqualTo((long)(TICKS * BYTES_PER_TICK),
            $"{TICKS} ticks with {moves} mob moves allocated {allocated} B ({(double)allocated / TICKS:F2} B per tick)");
    }
}
