using AwesomeAssertions;
using QuantumCore.Game.Skills;

namespace Game.Tests;

public class SkillFormulaTests
{
    private static readonly SkillFormulaVariables Vars = new()
    {
        K = 0.5, Lv = 50, Iq = 60, Str = 60, Dex = 30, Con = 40, Atk = 200, MaxHp = 5000, MaxSp = 800
    };

    [Theory]
    [InlineData("", 0)]
    [InlineData("NONE", 0)]
    [InlineData("150", 150)]
    [InlineData("0.8", 0.8)]
    [InlineData("1+2*3", 7)]
    [InlineData("(1+2)*3", 9)]
    [InlineData("10-4-3", 3)]
    [InlineData("64/4/2", 8)]
    [InlineData("2^3^2", 64)] // left associative, as the original
    [InlineData("2^-1", 0.5)]
    [InlineData("-2^2", -4)]
    [InlineData("-(1+9*k)", -5.5)]
    [InlineData("2*-3", -6)]
    [InlineData(" 50 +  140 * k ", 120)]
    [InlineData("atk + k", 200.5)] // 'k' inside 'atk' is not the skill power
    [InlineData("maxhp*0.2*k", 500)]
    [InlineData("floor(2+k*6)", 5)]
    [InlineData("min(iq, str*2) + max(1, 2)", 62)]
    [InlineData("sqrt(16) + abs(-3)", 7)]
    [InlineData("mod(10, 4)", 2)]
    [InlineData("number(5, 5)", 5)]
    [InlineData("irand(7,7)*2", 14)]
    public void Evaluates(string formula, double expected)
    {
        SkillFormula.TryEvaluate(formula, Vars, out var value).Should().BeTrue();
        value.Should().BeApproximately(expected, 1e-9);
    }

    [Theory]
    [InlineData(false, 200)]
    [InlineData(true, 300)]
    public void Number_DrawsBothBoundsInclusive(bool highest, double expected)
    {
        var dice = highest ? FixedRandom.Highest : FixedRandom.Lowest;

        SkillFormula.TryEvaluate("number(200,300)", Vars, out var value, dice).Should().BeTrue();
        value.Should().Be(expected);
        SkillFormula.TryEvaluate("number(300,200)", Vars, out value, dice).Should().BeTrue();
        value.Should().Be(expected, "the bounds may come in either order");
    }

    [Theory]
    [InlineData("1+")]
    [InlineData("(1+2")]
    [InlineData("1+2)")]
    [InlineData("foo*2")]
    [InlineData("unknown(1)")]
    [InlineData("floor(1,2)")]
    [InlineData("min(1)")]
    [InlineData("1/0")]
    [InlineData("2 3")]
    [InlineData("1..2")]
    [InlineData("number(0, 1/0)")]
    [InlineData("number(1, 3000000000)")]
    public void RejectsInvalid(string formula)
    {
        SkillFormula.TryEvaluate(formula, Vars, out var value).Should().BeFalse();
        value.Should().Be(0);
    }

    [Fact]
    public void LimitsNestingDepth()
    {
        var shallow = new string('(', 50) + "1" + new string(')', 50);
        var signs = new string('-', 10_000) + "1"; // even count of minus signs
        var deep = new string('(', 10_000) + "1" + new string(')', 10_000);

        SkillFormula.TryEvaluate(shallow, Vars, out var value).Should().BeTrue();
        value.Should().Be(1);
        SkillFormula.TryEvaluate(deep, Vars, out _).Should().BeFalse();
        SkillFormula.TryEvaluate(signs, Vars, out value).Should().BeTrue();
        value.Should().Be(1);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0.05)]
    [InlineData(20, 0.5)] // M1
    [InlineData(30, 0.82)] // G1
    [InlineData(40, 1.25)] // P
    public void ClassSkillKFollowsPowerTable(int level, double expected)
    {
        SkillFormula.ClassSkillK(level, 1).Should().BeApproximately(expected, 1e-9);
    }

    // Formulas from the original skill_proto; expected values as the original server gives them
    // (docs/qa/ulthar-v2-validation.md), truncated to integers.
    [Theory]
    // Berserk (vnum 3) M1: ATT_SPEED, MOV_SPEED, duration, SP, cooldown
    [InlineData("50*k", 20, 0, 0, 0, 25)]
    [InlineData("20*k", 20, 0, 0, 0, 10)]
    [InlineData("60+90*k", 20, 0, 0, 0, 105)]
    [InlineData("50+140*k", 20, 0, 0, 0, 120)]
    [InlineData("63+10*k", 20, 0, 0, 0, 68)]
    // Berserk P
    [InlineData("50*k", 40, 0, 0, 0, 62)]
    [InlineData("20*k", 40, 0, 0, 0, 25)]
    [InlineData("60+90*k", 40, 0, 0, 0, 172)]
    [InlineData("50+140*k", 40, 0, 0, 0, 225)]
    [InlineData("63+10*k", 40, 0, 0, 0, 75)]
    // Aura of the Sword (vnum 4) M1, level 50, STR 60: ATT_GRADE, duration, SP
    [InlineData("(100 + str + lv * 3)*k", 20, 50, 60, 0, 155)]
    [InlineData("30+50*k", 20, 50, 60, 0, 55)]
    [InlineData("100+200*k", 20, 50, 60, 0, 200)]
    // Hosin / Blessing (vnum 94) M1, IQ 60: RESIST_NORMAL, duration, SP
    [InlineData("(iq*0.3+5)*(2*k+0.5)/(k+1.5)", 20, 0, 0, 60, 17)]
    [InlineData("60+200*k", 20, 0, 0, 60, 160)]
    [InlineData("40+160*k", 20, 0, 0, 60, 120)]
    public void MatchesOriginalServer(string formula, int skillLevel, int lv, int str, int iq, int expected)
    {
        var vars = new SkillFormulaVariables { K = SkillFormula.ClassSkillK(skillLevel, 1), Lv = lv, Str = str, Iq = iq };

        SkillFormula.TryEvaluate(formula, vars, out var value).Should().BeTrue();
        ((int)value).Should().Be(expected);
    }
}
