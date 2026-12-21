using AwesomeAssertions;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.Core.Utils;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>The arithmetic of a skill's hit (S2-11): each rule a table of cases, the dice fixed</summary>
public class SkillDamageTests
{
    private static readonly SkillFormulaVariables Vars = new()
    {
        K = 0.5, Lv = 50, Iq = 60, Str = 60, Dex = 30, Con = 40, Atk = 200, Wep = 70, Mwep = 90, Ar = 0.8, Def = 10,
        MaxHp = 5000, MaxSp = 800
    };

    [Theory]
    [InlineData("SELFONLY", ESkillFlags.SELF_ONLY)]
    [InlineData("SELF_ONLY", ESkillFlags.SELF_ONLY)]
    [InlineData("use_melee_damage", ESkillFlags.USE_MELEE_DAMAGE)]
    [InlineData("ATTACK", ESkillFlags.ATTACK)]
    [InlineData("ATTACK_STUN", ESkillFlags.ATTACK_STUN)]
    [InlineData("ATTACKSTUN", ESkillFlags.ATTACK_STUN)]
    [InlineData("SPLASH", ESkillFlags.SPLASH)]
    public void FlagNames_AsTheDataFilesWriteThem_Parse(string text, ESkillFlags expected)
    {
        EnumUtils.TryParseEnum<ESkillFlags>(text, out var flag).Should().BeTrue();
        flag.Should().Be(expected);
    }

    [Fact]
    public void FlagNames_Unknown_DoNotParse() =>
        EnumUtils.TryParseEnum<ESkillFlags>("NOT_A_FLAG", out _).Should().BeFalse();

    // The compiled formula and the text one give the same number, for the original's formulas and for the dice at both ends
    [Theory]
    [InlineData("-(2*atk + (2*atk + 2*dex + 2*con + str*4)*k)")]
    [InlineData("100+k*1000/6")]
    [InlineData("(100 + str + lv * 3)*k")]
    [InlineData("-(1+9*k)*(wep+mwep)")]
    [InlineData("number(200,300)*k + irand(3,9)")]
    [InlineData("floor(2+k*6) + min(iq, str*2) - max(1, 2) + mod(10,4)")]
    [InlineData("maxhp*0.2*k + maxsp/(k+1.5)")]
    [InlineData("2^3^2 - sqrt(16) + abs(-3) - ar*def")]
    public void CompiledFormula_AgreesWithTheText(string text)
    {
        var compiled = CompiledFormula.TryCompile(text);
        compiled.Should().NotBeNull();
        foreach (var dice in new[] { FixedRandom.Lowest, FixedRandom.Highest })
        {
            SkillFormula.TryEvaluate(text, Vars, out var expected, dice).Should().BeTrue();
            compiled!.TryEvaluate(Vars, dice, out var actual).Should().BeTrue();
            actual.Should().BeApproximately(expected, 1e-9);
        }
    }

    [Theory]
    [InlineData("1+")]
    [InlineData("(1+2")]
    [InlineData("foo*2")]
    [InlineData("min(1)")]
    [InlineData("2 3")]
    public void CompiledFormula_Invalid_DoesNotCompile(string text) =>
        CompiledFormula.TryCompile(text).Should().BeNull();

    [Theory]
    [InlineData("1/0")]
    [InlineData("number(0, 1/0)")]
    [InlineData("number(1, 3000000000)")]
    public void CompiledFormula_CannotBeEvaluated_Fails(string text)
    {
        var compiled = CompiledFormula.TryCompile(text);
        (compiled is null || !compiled.TryEvaluate(Vars, FixedRandom.Lowest, out _)).Should().BeTrue();
    }

    [Fact]
    public void CompiledFormula_TooDeep_DoesNotCompile() =>
        CompiledFormula.TryCompile(new string('(', 10_000) + "1" + new string(')', 10_000)).Should().BeNull();

    [Theory]
    [InlineData(0, 1, 5)] // under 3: a scratch of 1 to 5
    [InlineData(2, 1, 5)]
    [InlineData(3, 3, 3)]
    [InlineData(500, 500, 500)]
    [InlineData(-40, 1, 5)]
    public void BattleDamage_UnderThree_IsAScratch(int damage, int lowest, int highest)
    {
        SkillDamage.BattleDamage(damage, FixedRandom.Lowest).Should().Be(lowest);
        SkillDamage.BattleDamage(damage, FixedRandom.Highest).Should().Be(highest);
    }

    [Theory]
    [InlineData(1000, true, 0.5, 1000)] // the one aimed at takes all of it
    [InlineData(1000, false, 0.5, 500)]
    [InlineData(1000, false, 0.25, 250)]
    [InlineData(333, false, 0.5, 166)] // cut off, not rounded
    public void Around_OnlyTheOthersTakeTheShare(int damage, bool main, double adjust, int expected) =>
        SkillDamage.Around(damage, main, adjust).Should().Be(expected);

    [Theory]
    // kind, damage, resist %, defence, pierces
    [InlineData(ESkillType.MELEE, 1000, 20, 100, false, 700)] // 1000 less 20%, less defence
    [InlineData(ESkillType.MELEE, 1000, 20, 100, true, 800)] // piercing keeps the defence out
    [InlineData(ESkillType.MELEE, 1000, -30, 0, false, 1300)] // a weakness
    [InlineData(ESkillType.RANGE, 1000, 20, 100, false, 800)] // a bow's skill ignores the defence here
    [InlineData(ESkillType.MAGIC, 1000, 50, 100, false, 500)]
    [InlineData(ESkillType.NORMAL, 1000, 50, 100, false, 1000)]
    public void Mitigate_ByTheKindOfSkill(ESkillType kind, int damage, int resist, int defence, bool pierces,
        int expected) => SkillDamage.Mitigate(damage, kind, resist, defence, pierces).Should().Be(expected);

    [Theory]
    [InlineData(0, 1, false)] // no chance, no stun
    [InlineData(100, 100, true)] // the roll at the chance
    [InlineData(100, 101, false)]
    [InlineData(1000, 1000, true)]
    public void Lands_TheRollWithinThePerMille(int perMille, int roll, bool expected) =>
        SkillDamage.Lands(perMille, roll).Should().Be(expected);

    private static readonly int[] Chances = [100, 90, 80, 70, 50, 30, 10, 5, 0];

    [Theory]
    [InlineData(50, 50, 100, true)] // the same level always takes
    [InlineData(50, 40, 100, true)]
    [InlineData(50, 51, 90, true)] // one level up: 90 %
    [InlineData(50, 51, 91, false)]
    [InlineData(50, 55, 30, true)]
    [InlineData(50, 55, 31, false)]
    [InlineData(50, 58, 1, false)] // 8 up: never
    [InlineData(50, 99, 1, false)] // more than the table: the last entry
    public void PoisonTakes_ByTheLevelDifference(int caster, int victim, int roll, bool expected) =>
        SkillDamage.PoisonTakes(caster, victim, Chances, roll).Should().Be(expected);

    [Theory]
    [InlineData(10000, 80, 800)]
    [InlineData(10000, 1, 10)]
    [InlineData(999, 50, 49)]
    [InlineData(10000, 0, 0)]
    [InlineData(10000, -5, 0)] // a reduction past the rate: none, not healing
    public void PoisonPerTick_IsAShareOfTheMaximumHp(long maxHp, int rate, int expected) =>
        SkillDamage.PoisonPerTick(maxHp, rate).Should().Be(expected);

    [Theory]
    [InlineData(0, 180, 180)]
    [InlineData(10, 350, 20)] // 360 round: 10 and 350 are 20 apart
    [InlineData(90, 270, 180)]
    [InlineData(300, 20, 80)]
    public void AngleBetween_IsTheShortWay(double a, double b, double expected) =>
        SkillDamage.AngleBetween(a, b).Should().BeApproximately(expected, 1e-9);

    [Theory]
    [InlineData(10, false, 1.5)] // from behind
    [InlineData(40, false, 1.0)] // from the side
    [InlineData(10, true, 2.0)] // a dagger adds
    [InlineData(40, true, 1.5)]
    public void AmbushAdjust_BehindAndTheDagger(double angle, bool dagger, double expected) =>
        SkillDamage.AmbushAdjust(angle, dagger, 35, 1.5, 1.0, 0.5).Should().BeApproximately(expected, 1e-9);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(9, 4)] // under 10: half
    [InlineData(10, 5)] // from 10: 5 and a quarter of the rest
    [InlineData(30, 10)]
    [InlineData(100, 27)]
    public void SoftCap_HalvesThenQuarters(int percentage, int expected) =>
        Entity.SoftCap(percentage).Should().Be(expected);
}

public class SkillCastTests
{
    [Fact]
    public void CountTarget_AllowsTheSkillsPacketsPerVictimAndNoMore()
    {
        var cast = new QuantumCore.Game.Skills.PlayerSkills.SkillCast();
        for (var i = 0; i < 3; i++) cast.CountTarget(7, 3).Should().BeTrue();
        cast.CountTarget(7, 3).Should().BeFalse("the fourth on the same victim");
        cast.CountTarget(8, 3).Should().BeTrue("another victim has its own count");
    }

    [Theory]
    [InlineData(0, 12, 12)] // no MaxHit in the table: the default, never unlimited
    [InlineData(5, 12, 5)]
    public void Start_NeverLeavesAnUnlimitedBudget(int maxHit, int fallback, int expected)
    {
        var cast = new QuantumCore.Game.Skills.PlayerSkills.SkillCast();
        cast.Start(new QuantumCore.API.Core.Models.SkillData { Id = QuantumCore.API.Game.Types.Skills.ESkill.THREE_WAY_CUT, Name = "t", MaxHit = (short)maxHit }, 1, false, 0, 0, fallback, 16);
        cast.HitsLeft.Should().Be(expected);
    }

    [Fact]
    public void CountTarget_StopsAtTheMostDifferentVictims()
    {
        var cast = new QuantumCore.Game.Skills.PlayerSkills.SkillCast();
        cast.Start(new QuantumCore.API.Core.Models.SkillData { Id = QuantumCore.API.Game.Types.Skills.ESkill.THREE_WAY_CUT, Name = "t" }, 1, false, 0, 0, 12, 3);
        for (uint vid = 1; vid <= 3; vid++) cast.CountTarget(vid, 1).Should().BeTrue();
        cast.CountTarget(4, 1).Should().BeFalse("a fourth victim");
    }

    [Theory]
    [InlineData(100, 20, 20)]
    [InlineData(100, 0, 0)]
    [InlineData(100, -50, 0)] // a table's negative percentage takes nothing
    [InlineData(-100, 50, 0)]
    public void AbsorbShare_NeverTakes(int dealt, int percent, int expected) =>
        SkillDamage.AbsorbShare(dealt, percent).Should().Be(expected);

    [Fact]
    public void Stop_LeavesNoHits()
    {
        var cast = new QuantumCore.Game.Skills.PlayerSkills.SkillCast { HitsLeft = 4 };
        cast.Stop();
        cast.HitsLeft.Should().Be(0);
    }
}
