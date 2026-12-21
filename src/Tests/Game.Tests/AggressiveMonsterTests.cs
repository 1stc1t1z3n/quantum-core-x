using AwesomeAssertions;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.Game.World.AI;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// An aggressive monster attacks the living player who gets inside the mob_proto's aggressive sight (2000 here), coming
/// by foot as much as appearing. Nothing is a target at the edge of the view (10 000), farther than a chase lasts.
/// </summary>
public class AggressiveMonsterTests
{
    private const int FAR = 100_000;
    private const int SIGHT = 2000; // TickWorld's mob_proto

    private static void Run(TickWorld world, int ms)
    {
        for (var i = 0; i < ms; i += 10) world.Tick(10);
    }

    private static (TickWorld World, MonsterEntity Mob, PlayerEntity Player) Setup(int players = 1,
        bool aggressive = true)
    {
        var world = new TickWorld(mobs: 1, players: players, spreadMobs: true, dice: new Random(1));
        var mob = world.Monsters[0];
        ((SimpleBehaviour)mob.Behaviour!).IsAggressive = aggressive;
        foreach (var p in world.Players)
        {
            p.Health = int.MaxValue;
            p.Move(mob.PositionX + FAR, mob.PositionY);
        }

        Run(world, 20);
        mob.Target = null;
        Run(world, 1000);
        return (world, mob, world.Players[0]);
    }

    /// <summary>The bug: it walks from the edge of the view to the monster, and the monster never noticed</summary>
    [Fact]
    public void APlayerWalksUpToIt_ItIsAttacked()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        mob.Asleep.Should().BeTrue();

        // 5 units a tick (500 a second) from the edge of the view
        for (var x = mob.PositionX + 10_050; x > mob.PositionX + 100 && player.Health == int.MaxValue; x -= 5)
        {
            player.Move(x, mob.PositionY);
            world.Tick(10);
            if (x > mob.PositionX + SIGHT) mob.Target.Should().BeNull("out of its sight");
        }

        Run(world, 3000);
        mob.Target.Should().Be(player);
        player.Health.Should().BeLessThan(int.MaxValue, "it hit");
    }

    [Fact]
    public void ThePlayerStopsJustOutOfSight_ItIsLeftAlone_AndOneStepMoreIsSeen()
    {
        var (world, mob, player) = Setup();
        using var _w = world;

        player.Move(mob.PositionX + SIGHT + 10, mob.PositionY);
        Run(world, 3000);
        mob.Target.Should().BeNull();
        mob.Asleep.Should().BeTrue();

        player.Move(mob.PositionX + SIGHT - 10, mob.PositionY);
        world.Tick(10);
        mob.Target.Should().Be(player);
    }

    [Fact]
    public void ANonAggressiveMonster_LeavesThemAlone()
    {
        var (world, mob, player) = Setup(aggressive: false);
        using var _w = world;
        player.Move(mob.PositionX + 300, mob.PositionY);
        Run(world, 3000);
        mob.Target.Should().BeNull();
        player.Health.Should().Be(int.MaxValue);
    }

    /// <summary>It was the monster that walked, in its random step, to the player who stands still</summary>
    [Fact]
    public void TheMonsterWalksUpToAStillPlayer_ItAttacks()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        player.Move(mob.PositionX + 3000, mob.PositionY);
        Run(world, 100);
        mob.Target.Should().BeNull("3000 is out of its sight");

        mob.Goto(mob.PositionX + 1500, mob.PositionY, world.Now);
        Run(world, 3000);

        mob.Target.Should().Be(player);
    }

    [Fact]
    public void ADeadPlayerIsNotATarget_AndRespawningInPlaceIsSeen()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        player.Die();
        player.Move(mob.PositionX + 500, mob.PositionY);
        Run(world, 3000);
        mob.Target.Should().BeNull();

        player.Respawn(false);
        world.Tick(10);
        mob.Target.Should().Be(player, "alive and 500 away: in the sight");
    }

    [Fact]
    public void WithSeveralPlayers_ItTakesALivingOneInSight_AndKeepsItsTarget()
    {
        var (world, mob, first) = Setup(players: 3);
        using var _w = world;
        var (dead, second) = (world.Players[1], world.Players[2]);
        dead.Die();
        dead.Move(mob.PositionX + 100, mob.PositionY);
        second.Move(mob.PositionX + 1500, mob.PositionY);
        Run(world, 20);
        mob.Target.Should().Be(second);

        first.Move(mob.PositionX + 200, mob.PositionY); // nearer, but it already has one
        Run(world, 20);
        mob.Target.Should().Be(second);
    }

    /// <summary>
    /// Even with a sight wider than the distance a chase is given up at, a target it lost is not taken back and lost
    /// again on every tick: it gives up at 4000 and takes nobody farther than 3999
    /// </summary>
    [Fact]
    public void AfterGivingUp_ItDoesNotAlternate()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        mob.Proto.AggressiveSight = 9000;
        var spawnX = mob.PositionX;
        player.Move(spawnX + 4500, mob.PositionY);
        world.Tick(10);
        mob.Target.Should().BeNull("beyond the 4000 where a chase ends");

        var changes = 0;
        for (var i = 0; i < 300; i++)
        {
            world.Tick(10);
            if (mob.Target is not null) changes++;
        }

        changes.Should().Be(0);
        mob.Proto.AggressiveSight = SIGHT;
    }

    [Fact]
    public void ARunningAwayCoward_DoesNotTurnAround()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        var ai = (SimpleBehaviour)mob.Behaviour!;
        ai.IsCoward = true;
        player.Move(mob.PositionX + 3000, mob.PositionY);
        mob.Damage(player, EDamageType.NORMAL, 1); // hit from afar: it flees
        Run(world, 500);
        mob.Target.Should().BeNull();
        player.Move(mob.PositionX + 500, mob.PositionY);
        Run(world, 500);
        mob.Target.Should().BeNull("it runs from who hit it");
    }

    [Fact]
    public void TheEdgeOfTheView_IsNoLongerATargetThatSendsItHome()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        var (x, y) = (mob.PositionX, mob.PositionY);
        player.Move(x + 9900, y);
        world.Tick(10);
        mob.NearbyEntities.Count.Should().Be(1);
        mob.Target.Should().BeNull();
        mob.State.Should().Be(EEntityState.IDLE);
        (mob.PositionX, mob.PositionY).Should().Be((x, y));
    }
}
