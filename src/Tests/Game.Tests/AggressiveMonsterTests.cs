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
    /// A target given up (more than 4000 away) with the sight wider than that: not taken again on every tick, and a
    /// player who stays outside 3999 is never a target
    /// </summary>
    [Fact]
    public void AfterGivingUp_ItDoesNotAlternate()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        mob.Proto.AggressiveSight = 9000;
        var (x, y) = (mob.PositionX, mob.PositionY);
        player.Move(x + 1500, y);
        world.Tick(10);
        mob.Target.Should().Be(player);

        player.Move(x + 4500, y);
        var changes = 0;
        for (var i = 0; i < 300; i++)
        {
            world.Tick(10);
            if (mob.Target is not null) changes++;
        }

        changes.Should().Be(0);
    }

    /// <summary>
    /// The player keeps out of its reach, in its sight: every time it gets near he is somewhere else, on the other side,
    /// so it zigzags around where it started
    /// </summary>
    private static (TickWorld World, MonsterEntity Mob, PlayerEntity Player, int X, int Y) Unreachable(bool hit)
    {
        var (world, mob, player) = Setup();
        var (x, y) = (mob.PositionX, mob.PositionY);
        player.Move(x + 700, y);
        if (hit) mob.Damage(player, EDamageType.NORMAL, 1);
        world.Tick(10);
        mob.Target.Should().Be(player);
        return (world, mob, player, x, y);
    }

    /// <summary>Ticks until it has no target, at most <paramref name="ms"/>; the time it took</summary>
    private static int Dodge(TickWorld world, MonsterEntity mob, PlayerEntity player, int ms)
    {
        var i = 0;
        for (; i < ms && (i == 0 || mob.Target is not null); i += 10)
        {
            world.Tick(10);
            if (Math.Abs(mob.PositionX - player.PositionX) < 300)
            {
                var side = player.PositionX > mob.PositionX ? -1 : 1;
                player.Move(mob.PositionX + side * 700, mob.PositionY);
            }
        }

        return i;
    }

    /// <summary>
    /// 15 s with the target out of reach: it gives up and goes home, and the player, who never left its sight, is not
    /// taken again on the way (that restarted the two rules, and the player took the monster where he wanted)
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivesUpAfterFifteenSeconds_GoesHome_ThenAttacksWhoIsInSight(bool hitFirst)
    {
        var (world, mob, player, x, y) = Unreachable(hitFirst);
        using var _w = world;
        var lost = Dodge(world, mob, player, 16_000);
        lost.Should().BeInRange(15_000, 15_500, "15 s without a hit, out of reach");
        mob.Target.Should().BeNull();
        mob.State.Should().Be(EEntityState.MOVING, "home is not where it is");
        player.Move(x + 1000, y); // still, in the sight of the monster and of its home
        for (var i = 0; i < 300 && mob.Target is null; i++)
        {
            world.Tick(10);
            if (mob.Target is null && mob.PositionX != x) mob.State.Should().Be(EEntityState.MOVING, "it is walking home");
        }

        mob.Target.Should().Be(player, "at home with the player in sight");
        (mob.PositionX, mob.PositionY).Should().Be((x, y), "and it got home before");
    }

    /// <summary>The player left in the middle of the way, out of the sight of the spawn: nobody to take at home</summary>
    [Fact]
    public void HomeWithNobodyInSight_ItStaysThere()
    {
        var (world, mob, player, x, y) = Unreachable(false);
        using var _w = world;
        Dodge(world, mob, player, 16_000).Should().BeLessThan(16_000);
        mob.Target.Should().BeNull();

        player.Move(x + 3000, y);
        Run(world, 8_000);

        (mob.PositionX, mob.PositionY).Should().Be((x, y));
        mob.Target.Should().BeNull();
    }

    [Fact]
    public void AHitOnTheWayHome_TurnsItAround()
    {
        var (world, mob, player, x, y) = Unreachable(false);
        using var _w = world;
        Dodge(world, mob, player, 16_000).Should().BeLessThan(16_000);
        mob.Target.Should().BeNull();
        mob.State.Should().Be(EEntityState.MOVING);

        mob.Damage(player, EDamageType.NORMAL, 1);
        world.Tick(10);

        mob.Target.Should().Be(player);
    }

    /// <summary>
    /// A player who walks away at the monster's own pace, always at reach: 15 s later, 7500 from where it started, it
    /// gives up (before: it never gave up, having never been hit)
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWalkingPlayerTakesItNowhereForever(bool hitFirst)
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        var (x, y) = (mob.PositionX, mob.PositionY);
        player.Move(x + 1000, y);
        if (hitFirst) mob.Damage(player, EDamageType.NORMAL, 1);
        world.Tick(10);
        mob.Target.Should().Be(player);

        var px = x + 1000;
        for (var i = 0; i < 1500 + 100; i++)
        {
            px = Math.Max(px, mob.PositionX + 1000); // 1000 ahead of it, out of reach, in the sight
            player.Move(px, y);
            world.Tick(10);
        }

        mob.Target.Should().BeNull("15 s without a hit and out of reach");
        var from = mob.PositionX;
        player.Move(x - 3000, y); // and he stops following
        Run(world, 25_000);
        mob.PositionX.Should().BeLessThan(from, "it goes back");
        Math.Abs(mob.PositionX - x).Should().BeLessThan(10);
    }

    /// <summary>A monster hitting a player who stays at reach does not give up for no reason</summary>
    [Fact]
    public void HittingAStillPlayerInReach_ItDoesNotGiveUp()
    {
        var (world, mob, player) = Setup();
        using var _w = world;
        player.Move(mob.PositionX + 100, mob.PositionY);
        Run(world, 40_000);
        mob.Target.Should().Be(player);
        player.Health.Should().BeLessThan(int.MaxValue);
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
