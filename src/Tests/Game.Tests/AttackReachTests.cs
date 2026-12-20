using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Core.Utils;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S2-04: the server refuses a normal hit on a target out of reach, from where it has the attacker after the moves
/// queued before the hit, as the original's battle_melee_attack (300 units, or 115 % of a melee monster's range).
/// </summary>
public class AttackReachTests
{
    /// <summary>
    /// The original's reach of a player's normal hit: one 300 for every weapon (a bow shoots through Shoot, not this
    /// packet); a melee monster that reaches further can be hit back from 115 % of its range (truncated, as the
    /// original's <c>(int)(range * 1.15f)</c>); the other battle types never widen it.
    /// </summary>
    [Theory]
    [InlineData(EBattleType.MELEE, 0, 300)]
    [InlineData(EBattleType.MELEE, 150, 300)] // 172 < 300
    [InlineData(EBattleType.MELEE, 260, 300)] // 260 × 1.15f = 298.99..., truncated: under the 300
    [InlineData(EBattleType.MELEE, 300, 345)]
    [InlineData(EBattleType.MELEE, 1000, 1150)]
    [InlineData(EBattleType.RANGE, 1000, 300)]
    [InlineData(EBattleType.MAGIC, 2000, 300)]
    [InlineData(EBattleType.POWER, 1000, 300)] // only BATTLE_TYPE_MELEE, as the original
    [InlineData(EBattleType.TANKER, 1000, 300)]
    public void Reach_ByTheMonstersBattleType(EBattleType type, ushort range, int expected)
    {
        PlayerEntity.MeleeReach(Mob(type, range)).Should().Be(expected);
    }

    [Fact]
    public void Reach_OfAPlayer_Is300()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        PlayerEntity.MeleeReach(world.Players[0]).Should().Be(PlayerEntity.MELEE_REACH).And.Be(300);
    }

    /// <summary>
    /// Measured with the original's DISTANCE_APPROX, so the same hits land: up to 313 on the axes and 312.5 at 45
    /// degrees, but only about 288 at 22.5
    /// </summary>
    [Theory]
    [InlineData(313, 0, true)] // approx 300: the last one in
    [InlineData(314, 0, false)] // approx 301
    [InlineData(0, -313, true)]
    [InlineData(221, 221, true)] // 312.5 real, approx 300
    [InlineData(222, 222, false)] // approx 301
    [InlineData(268, 111, false)] // 290 real at 22.5 degrees, approx 301: the original refuses it too
    [InlineData(260, 108, true)] // 281.5 real, approx 293
    public void Hit_AtAndPastTheReach(int dx, int dy, bool lands)
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + dx;
        mob.PositionY = player.PositionY + dy;
        var health = mob.Health;

        Hit(world, player, mob);

        (mob.Health < health).Should().Be(lands);
        world.Connections[0].Closed.Should().BeFalse("one refused hit is no abuse");
    }

    /// <summary>A refused hit is not shown to the players around (no AttackBroadcast) and does not move anyone back</summary>
    [Fact]
    public void RefusedHit_NoBroadcastAndNoCorrection()
    {
        using var world = new TickWorld(mobs: 1, players: 2);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + 1000;
        var watcher = world.Connections[1];
        watcher.Log = [];
        var x = player.PositionX;

        Hit(world, player, mob);

        watcher.Log.Should().NotContain(typeof(AttackBroadcast));
        watcher.Log.Should().NotContain(typeof(RemoveCharacter), "not put back as a refused move is");
        player.PositionX.Should().Be(x);
    }

    /// <summary>
    /// The attack motion the client sends before the hit (ATTACK or COMBO, with where it stands) runs first on the
    /// tick and places the character there, as the original's Move and Stop: the hit is measured from the new position
    /// </summary>
    [Theory]
    [InlineData(CharacterMovementType.ATTACK)]
    [InlineData(CharacterMovementType.COMBO)]
    [InlineData(CharacterMovementType.WAIT)]
    public void MoveThenHit_InTheSameTick_TheNewPositionCounts(CharacterMovementType type)
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + 600;
        var health = mob.Health;
        var move = new CharacterMove
        {
            MovementType = type, PositionX = player.PositionX + 400,
            PositionY = player.PositionY,
        };

        player.QueueForTheTick(new PlayerInbox.Item(move, 0, 0)).Should().BeTrue();
        player.QueueForTheTick(new PlayerInbox.Item(new Attack { Vid = mob.Vid }, 0, 0)).Should().BeTrue();
        world.Tick(0);

        mob.Health.Should().BeLessThan(health, "200 units from where the move put the player");
    }

    [Fact]
    public void Hit_FromTheOldPosition_WithoutTheMove_IsRefused()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + 600;
        var health = mob.Health;

        Hit(world, player, mob);

        mob.Health.Should().Be(health);
    }

    [Fact]
    public void DeadTarget_NothingAndNoAbuse()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.Damage(player, EDamageType.NORMAL, (int)mob.Health + 1);
        mob.Dead.Should().BeTrue();
        mob.PositionX = player.PositionX + 5000; // out of reach too: a dead target is checked first, as the original
        var watcher = world.Connections[0];
        watcher.Log = [];

        for (var i = 0; i < 20; i++) Hit(world, player, mob);

        watcher.Log.Should().NotContain(typeof(AttackBroadcast));
        world.Connections[0].Closed.Should().BeFalse("a dead target is not an abuse");
    }

    /// <summary>
    /// The lookup is the attacker's own map only: a vid that is not on it (another map, or a target despawned) finds
    /// nothing, and nothing is counted
    /// </summary>
    [Fact]
    public void DespawnedTarget_OrNotOnTheMap_Nothing()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.Map!.DespawnEntity(mob);
        world.Tick(0);
        var health = mob.Health;

        for (var i = 0; i < 20; i++)
        {
            Hit(world, player, mob);
            Hit(world, player, new Attack { Vid = 0xFFFF_FFF0 });
        }

        mob.Health.Should().Be(health);
        world.Connections[0].Closed.Should().BeFalse();
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(300, 0, 288)]
    [InlineData(-300, 0, 288)]
    [InlineData(0, 300, 288)]
    [InlineData(300, 300, 407)]
    [InlineData(-3_000_000, 1_000_000, 3_281_250)] // no overflow over a whole map
    public void DistanceApprox_AsTheOriginal(int dx, int dy, long expected)
    {
        MathUtils.DistanceApprox(dx, dy).Should().Be(expected);
    }

    /// <summary>
    /// Refused close to the reach (up to Game:Battle:AttackAbuseMargin past it, 500) the hit is only dropped, as the
    /// original's VICTIM_FAR: a target that ran off while the client lags. Past that it counts.
    /// </summary>
    [Theory]
    [InlineData(600, false)]
    [InlineData(833, false)] // approx 800: reach + margin, still only dropped
    [InlineData(834, true)] // approx 801
    public void RefusedHits_CountOnlyPastTheMargin(int dx, bool closes)
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + dx;
        var health = mob.Health;

        for (var i = 0; i < 10; i++) Hit(world, player, mob);

        mob.Health.Should().Be(health);
        world.Connections[0].Closed.Should().Be(closes);
    }

    /// <summary>
    /// A skill's hit (SkillMotion != 0: the client sends one per splash victim) is not a normal hit: no 300 and no
    /// abuse, as the original's ComputeSkill path; the skills' own reach is another item
    /// </summary>
    [Fact]
    public void SkillHits_NotCheckedAgainstTheNormalReach()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + 2000;

        var skillHit = new Attack { Vid = mob.Vid, SkillMotion = ESkill.THREE_WAY_CUT };
        for (var i = 0; i < 20; i++) Hit(world, player, skillHit);

        world.Connections[0].Closed.Should().BeFalse();
    }

    /// <summary>
    /// S2-04: a skill's target past its TargetRange + 50 (the original's ComputeSkill) is refused; past that by the
    /// margin (500) it counts as a hit out of reach
    /// </summary>
    [Theory]
    [InlineData(349, true, false)]
    [InlineData(849, false, false)]
    [InlineData(850, false, true)]
    public void SkillTargets_PastTheirRange(int dx, bool accepted, bool closes)
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + dx;
        var skill = new SkillData { Id = ESkill.THREE_WAY_CUT, TargetRange = 300 };

        for (var i = 0; i < 10; i++) player.AcceptSkillTarget(skill, mob).Should().Be(accepted);

        world.Connections[0].Closed.Should().Be(closes);
    }

    /// <summary>
    /// Refused hits count on the movement's abuse counter: Game:Battle:RefusedAttacksToKick (10) of them close the
    /// connection; a correction's worth decays every 10 s, so the same hits spread over time do not
    /// </summary>
    [Fact]
    public void RepeatedHitsOutOfReach_CloseTheConnection()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + 2000;

        for (var i = 0; i < 9; i++) Hit(world, player, mob);
        world.Connections[0].Closed.Should().BeFalse("9 of 10");

        Hit(world, player, mob);
        world.Connections[0].Closed.Should().BeTrue();
    }

    [Fact]
    public void RefusedHits_SpreadOverTime_DecayAndStay()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + 2000;

        for (var i = 0; i < 30; i++)
        {
            Hit(world, player, mob);
            world.Tick(5000); // half a correction decays every 5 s: what one refused hit adds
        }

        world.Connections[0].Closed.Should().BeFalse();
    }

    /// <summary>Rule 5: the check of a hit allocates nothing, landed or refused (as the drain of the queue)</summary>
    [Fact]
    public void RefusedHits_AllocateNothing()
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (player, mob) = Fighters(world);
        mob.PositionX = player.PositionX + 2000;
        var handlers = world.Get<TickPacketHandlers>();
        var attack = new Attack { Vid = mob.Vid };
        var pending = world.Get<SimulationThread>().Pending;

        long Round()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 4; i++) player.QueueForTheTick(new PlayerInbox.Item(attack, 0, 0));
            while (pending.TryDequeue(out _))
            {
            }

            player.DrainInbox(handlers);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Round(); // JIT
        Round().Should().Be(0);
        world.Connections[0].Closed.Should().BeFalse("8 of 10");
    }

    private static (PlayerEntity Player, MonsterEntity Mob) Fighters(TickWorld world)
    {
        var player = world.Players[0];
        var mob = (MonsterEntity)world.AnyMonster;
        mob.Health = 1_000_000_000;
        mob.PositionX = player.PositionX;
        mob.PositionY = player.PositionY;
        return (player, mob);
    }

    private static void Hit(TickWorld world, PlayerEntity player, MonsterEntity target) =>
        Hit(world, player, new Attack { Vid = target.Vid });

    private static void Hit(TickWorld world, PlayerEntity player, Attack attack)
    {
        player.QueueForTheTick(new PlayerInbox.Item(attack, 0, 0)).Should().BeTrue();
        world.Tick(0);
    }

    private static MonsterEntity Mob(EBattleType type, ushort range)
    {
        var monsters = Substitute.For<IMonsterManager>();
        monsters.GetMonster(101).Returns(new MonsterData
        {
            Id = 101, Hp = 100, Resists = new byte[11], BattleType = type, AttackRange = range,
        });
        var services = new ServiceCollection().AddLogging().AddSingleton(monsters)
            .AddSingleton(Substitute.For<IDropProvider>()).AddSingleton(Substitute.For<IAnimationManager>())
            .AddSingleton(Substitute.For<IWorld>()).BuildServiceProvider();
        return new MonsterEntity(monsters, Substitute.For<IDropProvider>(), Substitute.For<IAnimationManager>(),
            services, Substitute.For<IMap>(), NullLogger.Instance, 101, 0, 0);
    }
}
