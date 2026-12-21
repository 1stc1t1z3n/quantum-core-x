using AwesomeAssertions;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Networking;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// The bow as the original's CHARACTER::FlyTarget and Shoot: the target first (FlyTargeting), then the arrow (Shoot),
/// with an arrow spent from the worn stack and the damage of CalcArrowDamage, which falls 5 % a metre past 5 m
/// </summary>
public class BowTests
{
    private const uint BOW = 2000, ARROW = 8000, SWORD = 10;

    [Fact]
    public void Shot_DealsDamage_AndSpendsAnArrow()
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows: 10);
        var health = mob.Health;

        Shoot(world, player, mob);

        mob.Health.Should().BeLessThan(health);
        Arrows(player)!.Count.Should().Be(9);
    }

    [Fact]
    public void Shot_TheLastArrow_LeavesTheBody()
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows: 1);

        Shoot(world, player, mob);

        Arrows(player).Should().BeNull();
        Shoot(world, player, mob); // nothing left to shoot
    }

    /// <summary>A stack with a write in flight stays as it is, as for every other use of an item</summary>
    [Fact]
    public void Shot_WithTheArrowsBeingWritten_DoesNothing()
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows: 10);
        var health = mob.Health;
        var arrows = Arrows(player)!;

        player.Bag.Mark(arrows);
        Shoot(world, player, mob);
        mob.Health.Should().Be(health);
        arrows.Count.Should().Be(10);

        player.Bag.Unmark(arrows);
        Shoot(world, player, mob);
        mob.Health.Should().BeLessThan(health);
        arrows.Count.Should().Be(9);
    }

    [Theory]
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, BOW, 10)] // only a ninja, as the original
    [InlineData(EPlayerClassGendered.NINJA_FEMALE, SWORD, 10)] // no bow
    [InlineData(EPlayerClassGendered.NINJA_FEMALE, BOW, 0)] // no arrows
    public void Shot_WithoutTheRightJobBowAndArrows_DoesNothing(EPlayerClassGendered job, uint weapon, byte arrows)
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows, weapon, job);
        var health = mob.Health;

        Shoot(world, player, mob);

        mob.Health.Should().Be(health);
        if (arrows > 0) Arrows(player)!.Count.Should().Be(arrows);
    }

    [Fact]
    public void Shoot_WithoutATarget_OrASkillsShot_DoesNothing()
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows: 10);
        var health = mob.Health;

        Queue(player, new Shoot { Type = 0 }); // no FlyTargeting before
        Queue(player, new FlyTargeting { TargetVid = mob.Vid });
        Queue(player, new Shoot { Type = (byte)ESkill.FIRE_ARROW }); // skill damage is not on the server yet
        Queue(player, new Shoot { Type = 0 }); // the skill's shot used the target up
        world.Tick(0);

        mob.Health.Should().Be(health);
        Arrows(player)!.Count.Should().Be(10);
    }

    /// <summary>The original's CalcArrowDamage: 100 % up to 5 m (and 4 m more), then 5 % less a metre; 0 from 25 m</summary>
    [Fact]
    public void ArrowDamage_FallsWithTheDistance_AsTheOriginal()
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows: 10);
        var items = world.Get<IItemManager>();
        var bow = items.GetItem(BOW)!;
        var arrow = items.GetItem(ARROW)!;
        int At(int distance) => player.ArrowDamage(mob, bow, arrow, distance);

        var full = At(0);
        full.Should().BePositive();
        At(599).Should().Be(full, "gap 0");
        At(1500).Should().Be(full * 50 / 100, "gap 10");
        At(2499).Should().Be(full * 5 / 100, "gap 19");
        At(2500).Should().Be(0, "gap 20");
        PlayerEntity.BowReach(0).Should().Be(2499);
        PlayerEntity.BowReach(3).Should().Be(2799, "the bow distance bonus adds a metre each");
    }

    /// <summary>
    /// Past the reach the arrow is refused with nothing spent (the original spent it for no damage); past the reach
    /// by the margin (500) it counts as a hit out of reach: 10 close the connection
    /// </summary>
    [Theory]
    [InlineData(1500, true, false)]
    [InlineData(2999, false, false)]
    [InlineData(3000, false, true)]
    public void Shot_PastTheReach_IsRefused(int dx, bool lands, bool closes)
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows: 100);
        player.Random = FixedRandom.Highest;
        mob.PositionX = player.PositionX + dx;
        var health = mob.Health;

        for (var i = 0; i < 10; i++) Shoot(world, player, mob, nextTo: false);

        (mob.Health < health).Should().Be(lands);
        Arrows(player)!.Count.Should().Be((byte)(lands ? 90 : 100));
        world.Connections[0].Closed.Should().Be(closes);
    }

    /// <summary>The pace of the original's IS_SPEED_HACK: an arrow too soon after the last is refused, nothing spent</summary>
    [Fact]
    public void Shot_TooSoon_IsRefused()
    {
        using var world = World(paced: true);
        var (player, mob) = Archer(world, arrows: 10);
        var health = mob.Health;

        Shoot(world, player, mob);
        var afterOne = mob.Health;
        Shoot(world, player, mob);

        afterOne.Should().BeLessThan(health);
        mob.Health.Should().Be(afterOne);
        Arrows(player)!.Count.Should().Be(9);

        world.Tick(1000);
        Shoot(world, player, mob);
        mob.Health.Should().BeLessThan(afterOne);
    }

    /// <summary>The original: the branch that is not the archer's pays 5 SP an arrow, and without them shoots nothing</summary>
    [Theory]
    [InlineData(ESkillGroup.UNKNOWN, 0)]
    [InlineData(ESkillGroup.BRANCH_B, 0)]
    [InlineData(ESkillGroup.BRANCH_A, 5)]
    public void Shot_TheDaggerBranch_Pays5Sp(ESkillGroup group, int cost)
    {
        using var world = World();
        var (player, mob) = Archer(world, arrows: 10);
        player.Player.SkillGroup = group;
        player.Mana = 100;

        Shoot(world, player, mob);
        player.Mana.Should().Be(100 - cost);

        player.Mana = 4;
        var health = mob.Health;
        Shoot(world, player, mob);
        (mob.Health < health).Should().Be(cost == 0);
    }

    /// <summary>The arrow's flight is shown to the players around, not to the shooter (the original's PacketAround)</summary>
    [Fact]
    public void FlyTargeting_IsShownToTheOthers()
    {
        using var world = World(players: 2);
        var (player, mob) = Archer(world, arrows: 10);
        var other = world.Players[1];
        other.PositionX = player.PositionX;
        other.PositionY = player.PositionY;
        world.Tick(1000); // they see each other
        int shooter = world.Connections[0].Sent, watcher = world.Connections[1].Sent;

        Queue(player, new FlyTargeting { TargetVid = mob.Vid });
        world.Tick(0);

        world.Connections[0].Sent.Should().Be(shooter);
        world.Connections[1].Sent.Should().BeGreaterThan(watcher);
    }

    /// <summary>
    /// Rule 5: an arrow allocates only its packets and the arrows' row: the DamageInfo (32 B) and the arrows' new count
    /// (SetItem, 344 B with its sockets and bonuses), which the connection queues and serializes later, and the
    /// write-behind's op (193 B: the copy of the row and the op's place in the queue, which grows with the op: #181
    /// added the skill row to it, 8 B more; the movement log its reason, another 8). The flight goes to no one here.
    /// </summary>
    [Fact]
    public void AShotAllocatesOnlyItsPackets()
    {
        const int SHOTS = 200;
        using var world = World();
        var (player, mob) = Archer(world, arrows: 250);
        mob.Health = long.MaxValue / 2;
        var pvp = world.Get<PvpManager>();
        var fly = new FlyTargeting { TargetVid = mob.Vid };
        var shoot = new Shoot();
        var connection = world.Connections[0];

        void Shot()
        {
            FlyTargetingHandler.Apply(connection, fly);
            ShootHandler.Apply(connection, shoot, pvp);
        }

        for (var i = 0; i < 10; i++) Shot(); // JIT, and the monster's damage map

        var sentBefore = connection.Sent;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < SHOTS; i++) Shot();
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        (connection.Sent - sentBefore).Should().Be(2 * SHOTS, "the shooter gets its DamageInfo and the arrows' count");
        Arrows(player)!.Count.Should().Be(250 - 10 - SHOTS);
        // at most: the write-behind's queue grows in blocks, a few bytes a shot less on some runs
        allocated.Should().BeLessThanOrEqualTo(SHOTS * BYTES_PER_SHOT, $"{allocated / (double)SHOTS:F1} B per shot");
    }

    private const int BYTES_PER_SHOT = 32 + 344 + 201;

    private static TickWorld World(int players = 1, bool paced = false) =>
        new(mobs: 1, players: players, unpacedAttacks: !paced, items: new TickAllocationTests.Protos(
            Weapon(BOW, EWeaponType.BOW, [0, 0, 0, 10, 20, 0]), Weapon(SWORD, EWeaponType.SWORD, [0, 0, 0, 10, 20, 0]),
            Weapon(ARROW, EWeaponType.ARROW, [0, 0, 0, 7, 0, 0])));

    private static ItemData Weapon(uint vnum, EWeaponType type, int[] values) => new()
    {
        Id = vnum, Size = 1, Type = (byte)EItemType.WEAPON, Subtype = (byte)type,
        WearFlags = (uint)(type == EWeaponType.ARROW ? EWearFlags.ARROW : EWearFlags.WEAPON), Values = values,
    };

    private static (PlayerEntity Player, MonsterEntity Mob) Archer(TickWorld world, byte arrows, uint weapon = BOW,
        EPlayerClassGendered job = EPlayerClassGendered.NINJA_FEMALE)
    {
        var player = world.Players[0];
        player.Player.PlayerClass = job;
        player.Random = FixedRandom.Highest; // no dodge, no critical
        Wear(player, weapon, EquipmentSlot.WEAPON, 1);
        if (arrows > 0) Wear(player, ARROW, EquipmentSlot.ARROW, arrows);
        player.Health = int.MaxValue; // after the points the items recalculate: the monster hits back
        var mob = (MonsterEntity)world.AnyMonster;
        mob.Health = 1_000_000_000;
        mob.Stop();
        CombatTickTests.NextTo(mob, player);
        return (player, mob);
    }

    private static void Wear(PlayerEntity player, uint vnum, EquipmentSlot slot, byte count)
    {
        var bag = (Inventory)player.Inventory;
        var position = (ushort)(bag.Size + (long)slot);
        bag.SetEquipment(new ItemInstance
        {
            Id = Guid.NewGuid(), ItemId = vnum, Count = count, Window = WindowType.INVENTORY, Position = position,
        }, position);
    }

    private static ItemInstance? Arrows(PlayerEntity player) =>
        player.Inventory.EquipmentWindow.GetItem(EquipmentSlot.ARROW);

    private static void Queue(PlayerEntity player, IPacketSerializable packet) =>
        player.QueueForTheTick(new PlayerInbox.Item(packet, 0, 0)).Should().BeTrue();

    /// <summary>The target, then the arrow, as the client sends them; the monster stopped next to the player first</summary>
    private static void Shoot(TickWorld world, PlayerEntity player, MonsterEntity mob, bool nextTo = true)
    {
        mob.Stop();
        if (nextTo) CombatTickTests.NextTo(mob, player);
        Queue(player, new FlyTargeting { TargetVid = mob.Vid });
        Queue(player, new Shoot { Type = 0 });
        world.Tick(0);
    }
}
