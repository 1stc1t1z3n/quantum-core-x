using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// Allocation guard for a player's hit on a monster (rule 5), measured on the thread that runs it, not the process
/// (other tests' threads allocate meanwhile): what is left is the hit's two packets. The damage trace was built on
/// every hit, and sent as chat to the attacker, even with nobody asking for it.
/// </summary>
public class AttackAllocationTests
{
    private const int HITS = 1000;

    // DamageInfo (32 B, to the attacker) and AttackBroadcast (48 B, one object for every player in view). The
    // connection queues the object and serializes it later, so neither can be reused. Before: 4 KB a hit (the damage
    // trace, warnings logged on every hit, Enum.GetValues, Enum flag boxing, List.Find's closure, an unchecked log).
    private const int BYTES_PER_HIT = 80;

    [Fact]
    public void AHitAllocatesOnlyItsPackets()
    {
        using var world = new TickWorld(mobs: 1, players: 10, unpacedAttacks: true); // hits with no time between
        var mob = world.AnyMonster;
        mob.Health = long.MaxValue / 2; // never dies
        var attacker = world.Players[0];
        CombatTickTests.NextTo(mob, attacker); // within reach (S2-04)
        attacker.Random = FixedRandom.Lowest;
        var handler = new AttackHandler(NullLogger<AttackHandler>.Instance, null!); // a monster: no PvP check
        var attack = new Attack { Vid = mob.Vid };

        // not async: in Debug every async call allocates its state machine, which would count here
        void Hit()
        {
            var handled = handler.ExecuteAsync(new GamePacketContext<Attack>(attack, world.Connections[0]));
            if (!handled.IsCompletedSuccessfully) throw new InvalidOperationException("the handler is synchronous");
        }

        for (var i = 0; i < 100; i++) Hit(); // JIT, and the monster's damage map

        var sentBefore = world.Connections[0].Sent;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < HITS; i++) Hit();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        (world.Connections[0].Sent - sentBefore).Should().Be(HITS, "the attacker gets only its DamageInfo");
        allocated.Should().Be(HITS * BYTES_PER_HIT, $"{allocated / (double)HITS:F1} B per hit");
    }

    [Fact]
    public void TheDamageTrace_GoesOnlyToAPlayerWhoAskedForIt()
    {
        using var world = new TickWorld(mobs: 1, players: 2, unpacedAttacks: true);
        var mob = world.AnyMonster;
        mob.Health = long.MaxValue / 2;
        var attacker = world.Players[0];
        CombatTickTests.NextTo(mob, attacker); // within reach (S2-04)
        var handler = new AttackHandler(NullLogger<AttackHandler>.Instance, null!);
        var attack = new Attack { Vid = mob.Vid };
        int Hit()
        {
            var before = world.Connections[0].Sent;
            _ = handler.ExecuteAsync(new GamePacketContext<Attack>(attack, world.Connections[0]));
            return world.Connections[0].Sent - before;
        }

        Hit().Should().Be(1, "only the DamageInfo");
        attacker.DebugDamage = true; // /debug_damage
        Hit().Should().BeGreaterThan(1, "the trace comes as chat");
    }
}
