using AwesomeAssertions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.World;
using QuantumCore.Game.World.AI;

namespace Game.Tests;

/// <summary>
/// A mob's random step that lands off the map is refused (the original's IsMovablePosition finds no sectree there),
/// instead of throwing in Coordinates for a negative destination or walking out past the far edge.
/// </summary>
public class MobRandomMoveTests
{
    private const int MAP_SIZE = 25600; // one map unit, the map at the origin

    // the dice (S1-81): the step's angle as given (0 = +Y, 90 = +X: sin/cos), the longest step (700), the shortest wait
    private static FixedRandom Dice(int angle) => new((min, max) => (min, max) switch
    {
        (0, 360) => angle,
        _ => max == MOVE_MAX_EXCLUSIVE ? max - 1 : min,
    });

    private const int MOVE_MAX_EXCLUSIVE = 701;

    [Theory]
    [InlineData(100, 100, 225)] // next to the origin, stepping towards negative X and Y
    [InlineData(MAP_SIZE - 100, MAP_SIZE - 100, 45)] // next to the far corner, stepping past the edge
    [InlineData(100, MAP_SIZE - 100, 315)] // the other corners
    [InlineData(MAP_SIZE - 100, 100, 135)]
    public void RandomStepOffTheMapIsRefused(int x, int y, int angle)
    {
        var (ai, destinations) = Mob(x, y, Dice(angle));

        // every attempt (16 per move) lands off the map: the mob stays where it is, without an exception
        Tick(ai, 5).Should().NotThrow();
        destinations.Should().BeEmpty();
    }

    [Fact]
    public void RandomStepOnTheMapIsTaken()
    {
        var (ai, destinations) = Mob(100, 100, Dice(45));

        Tick(ai, 1)();

        // 700 units at 45 degrees: +494.97 on both axes, truncated
        destinations.Should().Equal((594, 594));
    }

    /// <summary>
    /// A mob in a fight does not wander: the random step is for an idle mob with no target, as the original's
    /// StateIdle. It wandered mid-fight every 10-20 s before, up to 700 units away from the one hitting it (whose hits
    /// were then out of reach: the flaky E2E kills)
    /// </summary>
    [Fact]
    public void AMobWithATarget_DoesNotWander()
    {
        var (ai, destinations) = Mob(100, 100, Dice(45), attackRange: 150, withTarget: true);

        Tick(ai, 5)();

        destinations.Should().BeEmpty("it stands next to its target, attacking");
    }

    private static (SimpleBehaviour Ai, List<(int X, int Y)> Destinations) Mob(int x, int y, Random dice,
        int attackRange = 0, bool withTarget = false)
    {
        var map = Substitute.For<IMap>();
        map.IsPositionInside(Arg.Any<int>(), Arg.Any<int>())
            .Returns(c => c.ArgAt<int>(0) is >= 0 and < MAP_SIZE && c.ArgAt<int>(1) is >= 0 and < MAP_SIZE);
        var mob = Substitute.For<IEntity>();
        mob.PositionX.Returns(x);
        mob.PositionY.Returns(y);
        mob.State.Returns(EEntityState.IDLE);
        mob.Map.Returns(map);
        var destinations = new List<(int X, int Y)>();
        mob.When(m => m.Goto(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<ServerTimestamp>()))
            .Do(c => destinations.Add((c.ArgAt<int>(0), c.ArgAt<int>(1))));

        var monsters = Substitute.For<IMonsterManager>();
        monsters.GetMonster(Arg.Any<uint>()).Returns(new MonsterData { AttackRange = (ushort)attackRange });
        var ai = new SimpleBehaviour(monsters, dice);
        ai.Init(mob);
        if (withTarget)
        {
            var target = Substitute.For<IEntity>(); // where the mob is: in its attack range
            target.PositionX.Returns(x);
            target.PositionY.Returns(y);
            target.Map.Returns(map);
            ai.Target = target;
        }

        return (ai, destinations);
    }

    private static Action Tick(SimpleBehaviour ai, int ticks) => () =>
    {
        var time = new FakeTimeProvider();
        var clock = new ServerClock(time);
        var step = TimeSpan.FromSeconds(30); // longer than the wait between random moves: every tick moves
        for (var i = 0; i < ticks; i++)
        {
            time.Advance(step);
            ai.Update(new TickContext(clock, step, clock.Now));
        }
    };
}
