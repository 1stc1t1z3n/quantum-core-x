using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// The world the tick benchmarks and allocation tests run in. Its monster had only a type: hit, it answered with
/// an empty DamageRange, threw on every tick, and PlayerAttackBenchmark measured that (and 14.5 M lines of log).
/// </summary>
public class TickWorldFixtureTests
{
    [Fact]
    public void AHitAndTheMonstersAnswer_ThrowNothing()
    {
        using var world = new TickWorld(mobs: 1, players: 2);
        var mob = world.AnyMonster;
        mob.Health = long.MaxValue / 2; // never dies
        var player = world.Players[0];
        player.Health = int.MaxValue; // nor does the player
        CombatTickTests.NextTo(mob, player); // within reach of the hit (S2-04)
        var handler = new AttackHandler(NullLogger<AttackHandler>.Instance, null!); // a monster: no PvP check
        var attack = new Attack { Vid = mob.Vid };
        var before = world.LoggedErrors;

        for (var i = 0; i < 50; i++)
        {
            _ = handler.ExecuteAsync(new GamePacketContext<Attack>(attack, world.Connections[0]),
                TestContext.Current.CancellationToken);
            world.Tick(100); // game time passes: the monster comes and hits back
        }

        (world.LoggedErrors - before).Should().Be(0, "nothing threw: {0}",
            string.Join(" | ", world.FirstErrors));
        mob.Health.Should().BeLessThan(long.MaxValue / 2, "the hits land");
        player.GetPoint(EPoint.HP).Should().BeLessThan(int.MaxValue, "the monster answers");
    }

    // S1-130 pin: an exception logged below Warning (Information) counts as an error too, as it already did; a
    // message without one does not
    [Fact]
    public void AnExceptionLoggedBelowWarning_Counts()
    {
        using var world = new TickWorld(mobs: 0, players: 0);
        var logger = world.Get<ILoggerFactory>().CreateLogger("S1-130");
        var before = world.LoggedErrors;

        logger.LogInformation(new InvalidOperationException("swallowed"), "Caught and logged");
        logger.LogInformation("Just a message");

        (world.LoggedErrors - before).Should().Be(1);
    }
}
