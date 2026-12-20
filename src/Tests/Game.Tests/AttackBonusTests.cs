using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>
/// F2-03: <see cref="Entity.CalculateAttackBonus"/> against the original's CalcAttBonus (battle.cpp), which the spec
/// follows in everything (docs/design/sistemas-do-client.md, section 1, Hélder's decision). Every step is <c>attack += attack Ã— bonus / 100</c> on the value so
/// far, truncated; the expected values are worked out by hand in each case.
/// </summary>
public class AttackBonusTests
{
    private const ERaceFlags ELEC = ERaceFlags.ATTACK_ELEC;

    public static TheoryData<string, ERaceFlags, EPoint[], uint[], int, int> AgainstMonsters => new()
    {
        // only the element: 1000 + 1000 × 20 / 100
        { "element only", ELEC, [EPoint.ATTACK_BONUS_ELEC], [20], 1000, 1200 },
        { "no element, no bonus", ERaceFlags.ANIMAL, [EPoint.ATTACK_BONUS_ELEC], [20], 1000, 1000 },
        // only the race: 1000 + 1000 × 20 / 100
        { "race only", ERaceFlags.ANIMAL, [EPoint.ATTACK_BONUS_ANIMAL], [20], 1000, 1200 },
        // the original's chain of "else": an ELEC animal gets the element and never the race, 1000 → 1200 (it was
        // 1200 → 1440 when they added up)
        { "element and race: only the element", ELEC | ERaceFlags.ANIMAL,
            [EPoint.ATTACK_BONUS_ELEC, EPoint.ATTACK_BONUS_ANIMAL], [20, 20], 1000, 1200 },
        // the same with a dark undead and an earth insect: every element comes before every race
        { "dark before undead", ERaceFlags.ATTACK_DARK | ERaceFlags.UNDEAD,
            [EPoint.ATTACK_BONUS_DARK, EPoint.ATTACK_BONUS_UNDEAD], [10, 50], 1000, 1100 },
        { "earth before tree", ERaceFlags.ATTACK_EARTH | ERaceFlags.TREE,
            [EPoint.ATTACK_BONUS_EARTH, EPoint.ATTACK_BONUS_TREE], [10, 50], 1000, 1100 },
        // an element monster with no bonus against its element still loses the race: 0 % → 1000
        { "element at 0 still hides the race", ELEC | ERaceFlags.ANIMAL, [EPoint.ATTACK_BONUS_ANIMAL], [20], 1000,
            1000 },
        // only the first race of the original's order: animal before undead
        { "first race", ERaceFlags.ANIMAL | ERaceFlags.UNDEAD,
            [EPoint.ATTACK_BONUS_ANIMAL, EPoint.ATTACK_BONUS_UNDEAD], [10, 50], 1000, 1100 },
        // only the first element of the original's order: lightning before wind
        { "first element", ELEC | ERaceFlags.ATTACK_WIND, [EPoint.ATTACK_BONUS_ELEC, EPoint.ATTACK_BONUS_WIND],
            [20, 50], 1000, 1200 },
        // as the original: ATT_FIRE and ATT_ICE give no attack bonus; points 50 and 51 go by the old FIRE/ICE race
        { "fire element: nothing", ERaceFlags.ATTACK_FIRE, [EPoint.ATTACK_BONUS_FIRE], [15], 1000, 1000 },
        { "old fire race", ERaceFlags.FIRE, [EPoint.ATTACK_BONUS_FIRE], [15], 1000, 1150 },
        { "fire element and fire race: the race", ERaceFlags.ATTACK_FIRE | ERaceFlags.FIRE,
            [EPoint.ATTACK_BONUS_FIRE], [15], 1000, 1150 },
        { "ice element: nothing", ERaceFlags.ATTACK_ICE, [EPoint.ATTACK_BONUS_ICE], [10], 1000, 1000 },
        { "old ice race", ERaceFlags.ICE, [EPoint.ATTACK_BONUS_ICE], [10], 1000, 1100 },
        // ATT_FIRE is not in the chain, so it does not hide the race: 1000 + 1000 × 10 / 100
        { "fire element animal: the race", ERaceFlags.ATTACK_FIRE | ERaceFlags.ANIMAL, [EPoint.ATTACK_BONUS_ANIMAL],
            [10], 1000, 1100 },
        { "earth", ERaceFlags.ATTACK_EARTH, [EPoint.ATTACK_BONUS_EARTH], [10], 1000, 1100 },
        { "dark", ERaceFlags.ATTACK_DARK, [EPoint.ATTACK_BONUS_DARK], [10], 1000, 1100 },
        // 999 Ã— 7 / 100 = 69.93 â†’ 69: 1068; 1068 Ã— 3 / 100 = 32.04 â†’ 32: 1100
        { "truncated per step", ELEC, [EPoint.ATTACK_BONUS_ELEC, EPoint.ATTACK_BONUS_MONSTER], [7, 3], 999, 1100 },
        // no limit in the calculation, as the original: 30 % (above the 20 % of Game:Battle:ElementApplyCap, which only
        // warns at the start about an item_proto) still gives 1000 + 300
        { "no cap on the element", ELEC, [EPoint.ATTACK_BONUS_ELEC], [30], 1000, 1300 },
        // the element, then the bonus against monsters, on the value so far: 1000 → 1200 → 1320
        { "element then monster", ELEC, [EPoint.ATTACK_BONUS_ELEC, EPoint.ATTACK_BONUS_MONSTER], [20, 10], 1000,
            1320 },
    };

    [Theory]
    [MemberData(nameof(AgainstMonsters))]
    public void PlayerAgainstMonster(string what, ERaceFlags race, EPoint[] points, uint[] values, int attack,
        int expected)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(values);
        var player = Fighter.Player(EPlayerClass.WARRIOR);
        for (var i = 0; i < points.Length; i++) player[points[i]] = values[i];

        player.CalculateAttackBonus(Fighter.Monster(race), attack).Should().Be(expected, what);
    }

    [Fact]
    public void Stone_MonsterThenStone_NotBoss()
    {
        var player = Fighter.Player(EPlayerClass.WARRIOR);
        player[EPoint.ATTACK_BONUS_MONSTER] = 10;
        player[EPoint.ATTACK_BONUS_STONE] = 20;
        player[EPoint.ATTACK_BONUS_BOSS] = 50;

        // 1000 â†’ 1100 â†’ 1320; a stone is never a boss here, as the original's IsBoss() && !IsStone()
        player.CalculateAttackBonus(Fighter.Monster(0, stone: true, boss: true), 1000).Should().Be(1320);
        player.CalculateAttackBonus(Fighter.Monster(0, boss: true), 1000).Should().Be(1650);
        player.CalculateAttackBonus(Fighter.Monster(0), 1000).Should().Be(1100);
    }

    [Fact]
    public void Pvp_HumanThenJobThenResist_NoElements()
    {
        var attacker = Fighter.Player(EPlayerClass.WARRIOR);
        attacker[EPoint.ATTACK_BONUS_HUMAN] = 10;
        attacker[EPoint.ATTACK_BONUS_SURA] = 20;
        attacker[EPoint.ATTACK_BONUS_WARRIOR] = 90; // the victim is a sura: not this one
        attacker[EPoint.ATTACK_BONUS_ELEC] = 50;
        attacker[EPoint.ATTACK_BONUS_MONSTER] = 50;
        var victim = Fighter.Player(EPlayerClass.SURA);
        victim[EPoint.RESIST_WARRIOR] = 10;
        victim[EPoint.RESIST_SURA] = 90; // the attacker is a warrior: not this one
        victim[EPoint.RESIST_ELECTRIC] = 50;

        // 1000 â†’ 1100 (human) â†’ 1320 (sura) â†’ 1320 âˆ’ 132 = 1188 (resistance to warriors)
        attacker.CalculateAttackBonus(victim, 1000).Should().Be(1188);
    }

    [Theory]
    [InlineData(EPlayerClass.WARRIOR, EPoint.ATTACK_BONUS_WARRIOR, EPoint.RESIST_WARRIOR)]
    [InlineData(EPlayerClass.NINJA, EPoint.ATTACK_BONUS_ASSASSIN, EPoint.RESIST_ASSASSIN)]
    [InlineData(EPlayerClass.SURA, EPoint.ATTACK_BONUS_SURA, EPoint.RESIST_SURA)]
    [InlineData(EPlayerClass.SHAMAN, EPoint.ATTACK_BONUS_SHAMAN, EPoint.RESIST_SHAMAN)]
    public void Pvp_EachJob(EPlayerClass job, EPoint bonus, EPoint resist)
    {
        var attacker = Fighter.Player(job);
        attacker[bonus] = 20;
        var victim = Fighter.Player(job);
        victim[resist] = 25;

        // 1000 â†’ 1200 â†’ 1200 âˆ’ 300 = 900
        attacker.CalculateAttackBonus(victim, 1000).Should().Be(900);
    }

    [Fact]
    public void PlayerAgainstMonster_MonsterHasNoClassResistance()
    {
        // the monster's own points are all 0: a warrior's hit stays whole
        Fighter.Player(EPlayerClass.WARRIOR).CalculateAttackBonus(Fighter.Monster(0), 1000).Should().Be(1000);
    }

    [Theory]
    [InlineData(ERaceFlags.ATTACK_FIRE, 850)] // 1000 âˆ’ 1000 Ã— 30 Ã— 50 / 10000 = 850: 0.3 % a point
    [InlineData(ERaceFlags.ATTACK_ELEC | ERaceFlags.ATTACK_FIRE, 1000)] // lightning first: its resistance is 0
    [InlineData(ERaceFlags.ANIMAL, 1000)] // no element
    public void MonsterAgainstPlayer_ResistancePerElement(ERaceFlags race, int expected)
    {
        var victim = Fighter.Player(EPlayerClass.WARRIOR);
        victim[EPoint.RESIST_FIRE] = 50;

        Fighter.Monster(race).CalculateAttackBonus(victim, 1000).Should().Be(expected);
    }

    [Theory]
    [InlineData(EPoint.RESIST_ELECTRIC, ERaceFlags.ATTACK_ELEC)]
    [InlineData(EPoint.RESIST_ICE, ERaceFlags.ATTACK_ICE)]
    [InlineData(EPoint.RESIST_WIND, ERaceFlags.ATTACK_WIND)]
    [InlineData(EPoint.RESIST_EARTH, ERaceFlags.ATTACK_EARTH)]
    [InlineData(EPoint.RESIST_DARK, ERaceFlags.ATTACK_DARK)]
    public void MonsterAgainstPlayer_EachElement(EPoint resist, ERaceFlags race)
    {
        var victim = Fighter.Player(EPlayerClass.WARRIOR);
        victim[resist] = 10;

        // 1000 Ã— 30 Ã— 10 / 10000 = 30
        Fighter.Monster(race).CalculateAttackBonus(victim, 1000).Should().Be(970);
    }

    // F2-20: the original's GetMobDamageRate (the mob_dam event flag) multiplies a monster's hit on a player first,
    // before the bonuses; each step truncated
    [Theory]
    [InlineData(ERaceFlags.ANIMAL, 150, 1000, 1500)] // 1000 × 150 / 100
    [InlineData(ERaceFlags.ANIMAL, 50, 1000, 500)]
    [InlineData(ERaceFlags.ANIMAL, 33, 999, 329)] // 999 × 33 / 100 = 329.67 → 329
    [InlineData(ERaceFlags.ANIMAL, 0, 1000, 0)]
    // 1000 × 150 / 100 = 1500; then the fire resistance: 1500 − 1500 × 30 × 50 / 10000 = 1500 − 225 = 1275
    [InlineData(ERaceFlags.ATTACK_FIRE, 150, 1000, 1275)]
    public void MonsterAgainstPlayer_EventRateFirst(ERaceFlags race, int rate, int attack, int expected)
    {
        var victim = Fighter.Player(EPlayerClass.WARRIOR);
        victim[EPoint.RESIST_FIRE] = 50;
        var monster = Fighter.Monster(race);
        monster.MobDamageRate = rate;

        monster.CalculateAttackBonus(victim, attack).Should().Be(expected);
    }

    [Fact]
    public void EventRate_OnlyAMonsterHittingAPlayer()
    {
        var monster = Fighter.Monster(0);
        monster.MobDamageRate = 200;
        var player = Fighter.Player(EPlayerClass.WARRIOR);
        player.MobDamageRate = 200; // never asked: a player is not a monster

        monster.CalculateAttackBonus(Fighter.Monster(0), 1000).Should().Be(1000, "a monster on a monster");
        player.CalculateAttackBonus(Fighter.Monster(0), 1000).Should().Be(1000, "a player on a monster");
        player.CalculateAttackBonus(Fighter.Player(EPlayerClass.SURA), 1000).Should().Be(1000, "PvP");
    }

    [Fact]
    public void MonsterEntity_ReadsTheConfiguredRate_OnEveryHit()
    {
        var config = new ReloadableConfiguration();
        var mob = Mob(new ServiceCollection().AddSingleton<IConfiguration>(config.Root).AddGameOptions());

        mob.GetMobDamageRate().Should().Be(100, "the default, as the original");
        config.Change("Game:Battle:MobDamageRate", "150"); // an event changes the configuration
        mob.GetMobDamageRate().Should().Be(150);
        // 1000 × 150 / 100 = 1500
        mob.CalculateAttackBonus(Fighter.Player(EPlayerClass.WARRIOR), 1000).Should().Be(1500);
        // a reload with an invalid value is refused: the hit, inside the tick, neither throws nor changes
        config.Change("Game:Battle:MobDamageRate", "-1");
        mob.CalculateAttackBonus(Fighter.Player(EPlayerClass.WARRIOR), 1000).Should().Be(1500);

        Mob(new ServiceCollection()).GetMobDamageRate().Should().Be(100, "without the options");
    }

    private static MonsterEntity Mob(IServiceCollection extra)
    {
        var monsters = Substitute.For<IMonsterManager>();
        monsters.GetMonster(101).Returns(new MonsterData { Id = 101, Hp = 100, Resists = new byte[11] });
        var services = extra.AddLogging().AddSingleton(monsters).AddSingleton(Substitute.For<IDropProvider>())
            .AddSingleton(Substitute.For<IAnimationManager>()).AddSingleton(Substitute.For<IWorld>())
            .BuildServiceProvider();
        return new MonsterEntity(monsters, Substitute.For<IDropProvider>(), Substitute.For<IAnimationManager>(),
            services, Substitute.For<IMap>(), NullLogger.Instance, 101, 0, 0);
    }

    [Fact]
    public void MonsterAgainstMonster_NoResistance()
    {
        var victim = Fighter.Monster(0);
        victim[EPoint.RESIST_FIRE] = 50;

        Fighter.Monster(ERaceFlags.ATTACK_FIRE).CalculateAttackBonus(victim, 1000).Should().Be(1000);
    }

    [Theory]
    [InlineData(ESkillFlags.WIND, 700)] // 1000 Ã— (100 âˆ’ 30) / 100
    [InlineData(ESkillFlags.WIND | ESkillFlags.FIRE, 350)] // 700 Ã— (100 âˆ’ 50) / 100
    [InlineData(ESkillFlags.ELEC, 900)]
    [InlineData(ESkillFlags.ATTACK, 1000)]
    public void Skill_AgainstMonster_LosesItsResistance(ESkillFlags flags, int expected)
    {
        var monster = Fighter.Monster(0);
        monster[EPoint.RESIST_WIND] = 30;
        monster[EPoint.RESIST_FIRE] = 50;
        monster[EPoint.RESIST_ELECTRIC] = 10;

        Entity.SkillElementResist(1000, flags, monster).Should().Be(expected);
    }

    /// <summary>
    /// #117 review: the mob_proto resistances are signed (the original's char cResists); Ulthar has some down to −30.
    /// A real monster with −30 fire takes 1000 × (100 + 30) / 100 = 1300 from a fire skill.
    /// </summary>
    [Fact]
    public void Skill_AgainstMonsterWithNegativeResistance_MoreDamage()
    {
        var monsters = Substitute.For<IMonsterManager>();
        var resists = new byte[11];
        resists[6] = unchecked((byte)(sbyte)-30); // MOB_RESIST_FIRE
        resists[9] = 20; // MOB_RESIST_WIND
        monsters.GetMonster(101).Returns(new MonsterData { Id = 101, Hp = 100, Resists = resists });
        using var services = new ServiceCollection().AddLogging().AddSingleton(monsters)
            .AddSingleton(Substitute.For<IDropProvider>()).AddSingleton(Substitute.For<IAnimationManager>())
            .AddSingleton(Substitute.For<IWorld>()).BuildServiceProvider();
        var map = Substitute.For<IMap>();
        var mob = new MonsterEntity(monsters, Substitute.For<IDropProvider>(), Substitute.For<IAnimationManager>(),
            services, map, NullLogger.Instance, 101, 0, 0);

        Entity.SkillElementResist(1000, ESkillFlags.FIRE, mob).Should().Be(1300);
        Entity.SkillElementResist(1000, ESkillFlags.WIND, mob).Should().Be(800);
        Entity.SkillElementResist(1000, ESkillFlags.FIRE | ESkillFlags.WIND, mob).Should().Be(1040); // 1300 × 0.8
    }

    /// <summary>
    /// The element path of a lightning skill on a real lightning monster with −30 lightning resistance (mob_proto,
    /// signed): the original's skill damage runs CalcAttBonus first and the resistance after, each step truncated:
    /// 999 + 999 × 20 / 100 = 999 + 199 = 1198; 1198 × (100 + 30) / 100 = 1557.4 → 1557
    /// </summary>
    [Fact]
    public void ElementBonusThenNegativeResistance_OnARealMonster()
    {
        var monsters = Substitute.For<IMonsterManager>();
        var resists = new byte[11];
        resists[7] = unchecked((byte)(sbyte)-30); // MOB_RESIST_ELEC
        monsters.GetMonster(101).Returns(new MonsterData
        {
            Id = 101, Hp = 100, Resists = resists, RaceFlag = (uint)(ELEC | ERaceFlags.ANIMAL),
        });
        using var services = new ServiceCollection().AddLogging().AddSingleton(monsters)
            .AddSingleton(Substitute.For<IDropProvider>()).AddSingleton(Substitute.For<IAnimationManager>())
            .AddSingleton(Substitute.For<IWorld>()).BuildServiceProvider();
        var mob = new MonsterEntity(monsters, Substitute.For<IDropProvider>(), Substitute.For<IAnimationManager>(),
            services, Substitute.For<IMap>(), NullLogger.Instance, 101, 0, 0);
        var player = Fighter.Player(EPlayerClass.SHAMAN);
        player[EPoint.ATTACK_BONUS_ELEC] = 20;
        player[EPoint.ATTACK_BONUS_ANIMAL] = 20; // the monster is an animal too: not counted

        var attack = player.CalculateAttackBonus(mob, 999);

        attack.Should().Be(1198);
        Entity.SkillElementResist(attack, ESkillFlags.ELEC, mob).Should().Be(1557);
    }

    [Fact]
    public void Skill_AgainstPlayer_NoElementResistance()
    {
        var player = Fighter.Player(EPlayerClass.WARRIOR);
        player[EPoint.RESIST_WIND] = 30;

        Entity.SkillElementResist(1000, ESkillFlags.WIND, player).Should().Be(1000);
    }

    /// <summary>An entity with settable points that is a player of a job or a monster of a race</summary>
    private sealed class Fighter(uint vid) : Entity(Substitute.For<IAnimationManager>(), vid)
    {
        private readonly Dictionary<EPoint, uint> _points = [];
        private ERaceFlags? _race;
        private EPlayerClass? _job;
        private bool _stone, _boss;

        public int MobDamageRate { get; set; } = 100;

        public static Fighter Player(EPlayerClass job) => new(1) { _job = job };

        public static Fighter Monster(ERaceFlags race, bool stone = false, bool boss = false) =>
            new(2) { _race = race, _stone = stone, _boss = boss };

        public uint this[EPoint point]
        {
            get => GetPoint(point);
            set => _points[point] = value;
        }

        public override ERaceFlags? MonsterRace => _race;
        public override EPlayerClass? Job => _job;
        public override bool IsStone => _stone;
        public override bool IsBoss => _boss;
        public override int GetMobDamageRate() => MobDamageRate;
        public override EEntityType Type => _job is null ? EEntityType.MONSTER : EEntityType.PLAYER;
        public override byte HealthPercentage => 100;
        public override EBattleType GetBattleType() => EBattleType.MELEE;
        public override int GetMinDamage() => 0;
        public override int GetMaxDamage() => 0;
        public override int GetBonusDamage() => 0;
        public override uint GetPoint(EPoint point) => _points.GetValueOrDefault(point);
        public override void SetPoint(EPoint point, uint value) => _points[point] = value;
        public override void AddPoint(EPoint point, int value) => _points[point] = (uint)(GetPoint(point) + value);

        protected override void OnNewNearbyEntity(IEntity entity)
        {
        }

        protected override void OnRemoveNearbyEntity(IEntity entity)
        {
        }

        public override void OnDespawn()
        {
        }

        public override void ShowEntity(IConnection connection)
        {
        }

        public override void HideEntity(IConnection connection)
        {
        }
    }
}
