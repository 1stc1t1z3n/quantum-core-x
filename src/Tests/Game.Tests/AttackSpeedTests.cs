using AwesomeAssertions;
using Microsoft.Extensions.FileProviders;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S2-04, part 2: the server refuses a normal hit that comes sooner than the original's IS_SPEED_HACK allows after
/// the last one on the same target: the fastest combo step of the race and weapon × 100 / (240 + attack speed),
/// halved with a dagger. The steps come from motions made up for these tests (<see cref="SyntheticMotions"/>).
/// </summary>
public class AttackSpeedTests(AttackSpeedTests.SyntheticMotions motions) : IClassFixture<AttackSpeedTests.SyntheticMotions>
{
    private const uint SWORD = 10, DAGGER = 1000, BOW = 2000, TWO_HANDED = 3000, BELL = 5000, FAN = 7000,
        ARROW = 8000, SPEAR = 8500;

    /// <summary>
    /// The original's GET_ATTACK_SPEED with the made-up motions: their lowest DirectInputTime × 1000, truncated from
    /// a float (0.7 is 699); a motion with 0 or none, or a weapon without motions, counts 1000, as bare-handed
    /// </summary>
    [Theory]
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, 0u, 100, 294)] // 1000 × 100 / 340
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, SWORD, 100, 205)] // 699: 0.7, 0 and none
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, SWORD, 170, 170)] // the client's highest attack speed
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, TWO_HANDED, 100, 205)] // as a sword, the original's rule
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, BOW, 100, 264)] // 899: bow/attack.msa
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, DAGGER, 100, 147)] // no motions: 1000, halved
    [InlineData(EPlayerClassGendered.WARRIOR_FEMALE, SWORD, 100, 88)] // pc2, only its combo_04: 300
    [InlineData(EPlayerClassGendered.NINJA_FEMALE, DAGGER, 100, 66)] // 449 of 500 and 449, halved
    [InlineData(EPlayerClassGendered.NINJA_FEMALE, SWORD, 100, 235)] // 800
    [InlineData(EPlayerClassGendered.NINJA_MALE, DAGGER, 100, 147)] // pc2: none
    [InlineData(EPlayerClassGendered.SURA_MALE, SWORD, 100, 294)]
    [InlineData(EPlayerClassGendered.SHAMAN_FEMALE, BELL, 100, 161)] // 550
    [InlineData(EPlayerClassGendered.SHAMAN_FEMALE, BELL, 0, 229)]
    [InlineData(EPlayerClassGendered.SHAMAN_FEMALE, FAN, 100, 294)]
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, ARROW, 100, 294)] // no motions in the original's list
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, SPEAR, 100, 294)]
    public void Interval_AsTheOriginal(EPlayerClassGendered race, uint weapon, byte attackSpeed, int expected)
    {
        using var world = World(mobs: 0);
        var player = world.Players[0];
        player.Player.PlayerClass = race;
        if (weapon != 0) Wear(player, weapon);
        player.AttackSpeed = attackSpeed;

        player.AttackInterval().Should().Be(expected);
    }

    /// <summary>
    /// Without combo motions in the game data (the CI), every weapon counts the fastest step known, 400: no legit
    /// combo refused (the original's 1000 would refuse a 411 ms step at speed 170). Bare-handed stays 1000.
    /// </summary>
    [Theory]
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, SWORD, 117)] // 400 × 100 / 340
    [InlineData(EPlayerClassGendered.NINJA_FEMALE, DAGGER, 58)]
    [InlineData(EPlayerClassGendered.SHAMAN_MALE, BOW, 117)]
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, 0u, 294)]
    public void WithoutMotions_TheFastestKnown(EPlayerClassGendered race, uint weapon, int expected)
    {
        using var world = World(mobs: 0, data: null);
        var player = world.Players[0];
        player.Player.PlayerClass = race;
        if (weapon != 0) Wear(player, weapon);

        player.AttackInterval().Should().Be(expected);
    }

    /// <summary>
    /// A warrior's sword combo at the client's highest attack speed (170): its fastest step, 699 ms / 1.7, is 412
    /// ms between hits, well over the 170 ms limit. Even 20 % faster than that (330 ms) lands, as in the original,
    /// whose 240 on top of the attack speed leaves legit combos a wide margin.
    /// </summary>
    [Theory]
    [InlineData(412)]
    [InlineData(330)]
    public void Combo_AtTheHighestAttackSpeed_Lands(int gapMs)
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        player.AttackSpeed = 170;

        for (var i = 0; i < 30; i++) Lands(world, player, mob, gapMs).Should().BeTrue($"hit {i}");

        world.Connections[0].Closed.Should().BeFalse();
    }

    /// <summary>At the limit a hit lands; 20 % sooner it is refused, and so are the next ones at that pace</summary>
    [Fact]
    public void Hit_AtTheLimit_Lands_20PercentSooner_Refused()
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        player.AttackSpeed = 170;
        var limit = player.AttackInterval();
        limit.Should().Be(170);

        Lands(world, player, mob, 0).Should().BeTrue("the first hit");
        Lands(world, player, mob, limit).Should().BeTrue("at the limit");
        for (var i = 0; i < 5; i++) Lands(world, player, mob, limit * 0.8).Should().BeFalse($"hit {i}, 20 % sooner");
        Lands(world, player, mob, limit).Should().BeTrue("the pace back to the limit");
    }

    /// <summary>
    /// The limit is the weapon worn at each hit: a ninja's sword (235 ms) refuses hits every 100 ms, its dagger (66
    /// ms) lets them land, and the sword again refuses them
    /// </summary>
    [Fact]
    public void WeaponChange_TheLimitFollowsTheWeapon()
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.NINJA_FEMALE, SWORD);
        var sword = player.Inventory.EquipmentWindow.Weapon!;
        Lands(world, player, mob, 0).Should().BeTrue();
        Lands(world, player, mob, 100).Should().BeFalse("sword: 235 ms");

        player.Inventory.RemoveEquipment(sword);
        var dagger = Wear(player, DAGGER);
        player.AttackInterval().Should().Be(66);
        for (var i = 0; i < 5; i++) Lands(world, player, mob, 100).Should().BeTrue($"dagger, hit {i}");

        player.Inventory.RemoveEquipment(dagger);
        Wear(player, SWORD);
        Lands(world, player, mob, 100).Should().BeFalse("the sword again");
        player.Inventory.RemoveEquipment(player.Inventory.EquipmentWindow.Weapon!);
        player.Health = int.MaxValue;
        Lands(world, player, mob, 100).Should().BeFalse("bare-handed: 294 ms");
        Lands(world, player, mob, 300).Should().BeTrue();
    }

    /// <summary>
    /// A legit player with network hiccups: after 1 s of lag the client's hits arrive at once (10 in a tick: one
    /// lands, 9 refused). One such burst every 10 s, for 5 minutes, never closes the connection: the counter loses
    /// what a burst adds (9 × 1/50 of the score) in those 10 s.
    /// </summary>
    [Fact]
    public void LagBursts_Every10Seconds_NeverClose()
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        player.AttackSpeed = 170;

        for (var burst = 0; burst < 30; burst++) Burst(world, player, mob, 10_000);

        world.Connections[0].Closed.Should().BeFalse();
    }

    /// <summary>
    /// Where the limit is: a burst every 5 s adds more than the counter loses, and closes the connection within a
    /// minute (the original: 50 refused in a minute)
    /// </summary>
    [Fact]
    public void LagBursts_Every5Seconds_CloseWithinAMinute()
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        player.AttackSpeed = 170;

        var bursts = 0;
        while (!world.Connections[0].Closed && bursts < 30)
        {
            Burst(world, player, mob, 5_000);
            bursts++;
        }

        world.Connections[0].Closed.Should().BeTrue();
        bursts.Should().BeInRange(5, 12, "9 × 0.1 in, 0.5 out every 5 s: about a minute");
    }

    /// <summary>
    /// The original's second check: a target this player was the last to hit refuses a hit sooner than the limit
    /// even with another target in between, so hitting two in turns is no way around it
    /// </summary>
    [Fact]
    public void TwoTargetsInTurns_StillRefused()
    {
        using var world = World(mobs: 2);
        var player = world.Players[0];
        player.Health = int.MaxValue;
        var mobs = world.Monsters;
        foreach (var m in mobs) NextTo(m, player);

        Lands(world, player, mobs[0], 0).Should().BeTrue();
        Lands(world, player, mobs[1], 100).Should().BeTrue("another target");
        Lands(world, player, mobs[0], 100).Should().BeFalse("200 ms after its last hit, the limit is 294");
        Lands(world, player, mobs[1], 300).Should().BeTrue();
    }

    /// <summary>
    /// Too-fast hits count on the movement's abuse counter: Game:Battle:FastAttacksToKick (50, the original's
    /// SPEEDHACK_LIMIT_COUNT) of them close the connection
    /// </summary>
    [Fact]
    public void FiftyTooFastHits_CloseTheConnection()
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        Lands(world, player, mob, 0).Should().BeTrue();

        for (var i = 0; i < 49; i++) Lands(world, player, mob, 0).Should().BeFalse();
        world.Connections[0].Closed.Should().BeFalse("49 of 50");

        Lands(world, player, mob, 0);
        world.Connections[0].Closed.Should().BeTrue();
    }

    /// <summary>
    /// Game:Battle:FastAttacksToKick = 0, as the original's European locales: the hits are still refused, but never
    /// close the connection (only a warning in the log)
    /// </summary>
    [Fact]
    public void KickOff_TooFastHitsRefusedButNeverClose()
    {
        using var world = World(settings: new Dictionary<string, string?> { ["Game:Battle:FastAttacksToKick"] = "0" });
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        Lands(world, player, mob, 0).Should().BeTrue();

        for (var i = 0; i < 200; i++) Lands(world, player, mob, 0).Should().BeFalse();

        world.Connections[0].Closed.Should().BeFalse();
    }

    /// <summary>A skill's hits (one packet per splash victim) are not checked against the normal hit's pace</summary>
    [Fact]
    public void SkillHits_NotPaced()
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        var skill = new Attack { Vid = mob.Vid, SkillMotion = ESkill.THREE_WAY_CUT };

        for (var i = 0; i < 60; i++)
        {
            player.QueueForTheTick(new PlayerInbox.Item(skill, 0, 0)).Should().BeTrue();
            world.Tick(0);
        }

        world.Connections[0].Closed.Should().BeFalse();
    }

    /// <summary>Rule 5: refusing a hit as too fast allocates nothing</summary>
    [Fact]
    public void TooFastHits_AllocateNothing()
    {
        using var world = World();
        var (player, mob) = Fighters(world, EPlayerClassGendered.WARRIOR_MALE, SWORD);
        var handlers = world.Get<TickPacketHandlers>();
        var attack = new Attack { Vid = mob.Vid };
        var pending = world.Get<SimulationThread>().Pending;
        Lands(world, player, mob, 0).Should().BeTrue();
        Still(mob, player);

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
        world.Connections[0].Closed.Should().BeFalse("8 of 50");
    }

    private TickWorld World(int mobs = 1, IReadOnlyDictionary<string, string?>? settings = null) =>
        World(mobs, motions.Files, settings);

    /// <summary>A world with <paramref name="data"/> as the game data, the combo speeds loaded from it</summary>
    private static TickWorld World(int mobs, IFileProvider? data, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var world = new TickWorld(mobs: mobs, players: 1, settings: settings, data: data, items: Items());
#pragma warning disable VSTHRD002 // a test's setup, before any tick: no context to deadlock on
        world.Get<ComboSpeeds>().LoadAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        return world;
    }

    private static TickAllocationTests.Protos Items() => new(
        Weapon(SWORD, EWeaponType.SWORD), Weapon(DAGGER, EWeaponType.DAGGER), Weapon(BOW, EWeaponType.BOW),
        Weapon(TWO_HANDED, EWeaponType.TWO_HANDED), Weapon(BELL, EWeaponType.BELL), Weapon(FAN, EWeaponType.FAN),
        Weapon(ARROW, EWeaponType.ARROW), Weapon(SPEAR, EWeaponType.MOUNT_SPEAR));

    private static ItemData Weapon(uint vnum, EWeaponType type) => new()
    {
        Id = vnum, Size = 1, Type = (byte)EItemType.WEAPON, Subtype = (byte)type,
        WearFlags = (uint)EWearFlags.WEAPON, Values = [0, 0, 0, 10, 20, 0],
    };

    private static ItemInstance Wear(PlayerEntity player, uint vnum)
    {
        var bag = (Inventory)player.Inventory;
        var position = (ushort)(bag.Size + (long)EquipmentSlot.WEAPON);
        var item = new ItemInstance
        {
            Id = Guid.NewGuid(), ItemId = vnum, Count = 1, Window = WindowType.INVENTORY, Position = position,
        };
        bag.SetEquipment(item, position);
        player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(item);
        player.Health = int.MaxValue; // after the points the item recalculates: the monster hits back
        return item;
    }

    private static (PlayerEntity Player, MonsterEntity Mob) Fighters(TickWorld world, EPlayerClassGendered race,
        uint weapon)
    {
        var player = world.Players[0];
        player.Player.PlayerClass = race;
        Wear(player, weapon);
        var mob = world.Monsters[0];
        NextTo(mob, player);
        return (player, mob);
    }

    private static void NextTo(MonsterEntity mob, PlayerEntity player)
    {
        mob.Health = 1_000_000_000;
        Still(mob, player);
    }

    /// <summary>The monster stopped next to the player: hit, it walks on its own between the ticks</summary>
    private static void Still(MonsterEntity mob, PlayerEntity player)
    {
        mob.Stop();
        CombatTickTests.NextTo(mob, player);
    }

    /// <summary>
    /// <paramref name="gapMs"/> of lag, then 10 hits at once in the same tick: the first lands
    /// </summary>
    private static void Burst(TickWorld world, PlayerEntity player, MonsterEntity mob, double gapMs)
    {
        Still(mob, player);
        var health = mob.Health;
        var attack = new Attack { Vid = mob.Vid };
        for (var i = 0; i < 10; i++) player.QueueForTheTick(new PlayerInbox.Item(attack, 0, 0)).Should().BeTrue();
        world.Tick(gapMs);
        mob.Health.Should().BeLessThan(health, "the first of the burst");
    }

    /// <summary>
    /// The hit comes <paramref name="gapMs"/> after the last one, on the monster put back next to the player; true
    /// if it did damage
    /// </summary>
    private static bool Lands(TickWorld world, PlayerEntity player, MonsterEntity mob, double gapMs)
    {
        Still(mob, player);
        var health = mob.Health;
        player.QueueForTheTick(new PlayerInbox.Item(new Attack { Vid = mob.Vid }, 0, 0)).Should().BeTrue();
        world.Tick(gapMs);
        return mob.Health < health;
    }

    /// <summary>
    /// Combo motions made up for these tests (not the game's), in a temporary folder: warrior sword 0.7 (699), 0 and
    /// none; warrior bow 0.9; ninja (female) dagger 0.5 and 0.45, sword 0.8; shaman (female) bell 0.55; pc2 warrior
    /// sword only its combo_04, 0.3
    /// </summary>
    public sealed class SyntheticMotions : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("qc-motions-").FullName;

        public SyntheticMotions()
        {
            Motion("pc/warrior/onehand_sword/combo_01.msa", "0.700000");
            Motion("pc/warrior/onehand_sword/combo_02.msa", "0.000000");
            Motion("pc/warrior/onehand_sword/combo_03.msa", null);
            Motion("pc/warrior/bow/attack.msa", "0.9");
            Motion("pc/assassin/dualhand_sword/combo_01.msa", "0.5");
            Motion("pc/assassin/dualhand_sword/combo_02.msa", "0.45");
            Motion("pc/assassin/onehand_sword/combo_01.msa", "0.8");
            Motion("pc/shaman/bell/combo_01.msa", "0.55");
            Motion("pc2/warrior/onehand_sword/combo_04.msa", "0.3");
            Files = new PhysicalFileProvider(_root);
        }

        public PhysicalFileProvider Files { get; }

        private void Motion(string path, string? directInputTime)
        {
            var file = Path.Combine(_root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var combo = directInputTime is null
                ? ""
                : "Group ComboInputData\n{\n    PreInputTime 0.1\n    DirectInputTime " + directInputTime + "\n}\n";
            File.WriteAllText(file, "ScriptType MotionData\nMotionDuration 1.0\n" + combo);
        }

        public void Dispose()
        {
            Files.Dispose();
            Directory.Delete(_root, recursive: true);
        }
    }
}
