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

    [Theory]
    [InlineData(100, 100)] // next to the origin: most random steps (300..700) go negative
    [InlineData(MAP_SIZE - 100, MAP_SIZE - 100)] // next to the far corner: most go past the edge
    public void RandomStepNearTheEdgeStaysOnTheMap(int x, int y)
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
        monsters.GetMonster(Arg.Any<uint>()).Returns(new MonsterData());
        var ai = new SimpleBehaviour(monsters);
        ai.Init(mob);

        var time = new FakeTimeProvider();
        var clock = new ServerClock(time);
        var step = TimeSpan.FromSeconds(30); // longer than the 10..20 s between random moves: every tick moves
        // the step is random: enough ticks that the old code hit a destination off the map on (almost) every run
        for (var i = 0; i < 200; i++)
        {
            time.Advance(step);
            var tick = () => ai.Update(new TickContext(clock, step, clock.Now));
            tick.Should().NotThrow();
        }

        destinations.Should().NotBeEmpty();
        destinations.Should().OnlyContain(d => d.X >= 0 && d.X < MAP_SIZE && d.Y >= 0 && d.Y < MAP_SIZE);
    }
}
