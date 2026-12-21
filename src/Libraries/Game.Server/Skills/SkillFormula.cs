using System.Collections.Concurrent;
using QuantumCore.Core.Utils;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests (S1-81)

namespace QuantumCore.Game.Skills;

/// <summary>
/// Values a skill formula (skill_proto polys) can reference. All of them come from the caster.
/// </summary>
public readonly record struct SkillFormulaVariables
{
    /// <summary>Skill power: power-by-level / 100 * max level for class skills, the raw level for passives.</summary>
    public double K { get; init; }

    public double Lv { get; init; }
    public double Iq { get; init; }
    public double Str { get; init; }
    public double Dex { get; init; }
    public double Con { get; init; }
    public double Atk { get; init; }
    public double Mwep { get; init; }

    /// <summary>The weapon's physical value of this hit (<c>wep</c>)</summary>
    public double Wep { get; init; }

    /// <summary>The ambush bonus in percent / 100 (<c>ek</c>)</summary>
    public double Ek { get; init; }
    public double Ar { get; init; }
    public double Def { get; init; }
    public double Odef { get; init; }
    public double MaxHp { get; init; }
    public double MaxSp { get; init; }
    public double MaxV { get; init; }

    /// <summary>Current SP (or HP for skills paid with HP); only SP cost formulas use it.</summary>
    public double V { get; init; }
    public double Chain { get; init; }
    public double HorseLevel { get; init; }
}

/// <summary>
/// Evaluates skill formulas such as <c>(iq*0.3+5)*(2*k+0.5)/(k+1.5)</c>: numbers with decimals,
/// <c>+ - * / ^</c>, parentheses, unary minus, the variables of <see cref="SkillFormulaVariables"/> and the
/// functions floor, min, max, sqrt, abs, mod, number/irand (random integer between a and b, inclusive).
/// </summary>
public static class SkillFormula
{
    private static readonly ConcurrentDictionary<string, CompiledFormula?> Compiled = new(StringComparer.Ordinal);

    /// <summary>
    /// Evaluates <paramref name="formula"/>, compiled once per text by <see cref="CompiledFormula"/> (the one grammar).
    /// Empty and "none" evaluate to 0. Returns false for a formula that does not parse or does not give a finite number.
    /// </summary>
    /// <param name="random">the dice of number(a,b); <see cref="SecureRandom"/> when null</param>
    public static bool TryEvaluate(string? formula, in SkillFormulaVariables variables, out double result,
        Random? random = null)
    {
        result = 0;
        var compiled = Compiled.GetOrAdd(formula ?? "", static text => CompiledFormula.TryCompile(text));
        if (compiled is null || !compiled.TryEvaluate(variables, random ?? SecureRandom.Instance, out var value)) return false;

        result = value;
        return true;
    }

    /// <summary>
    /// k of a class skill: power of the skill level (percent) * max level / 100, as the original server does.
    /// Max level is 1 for class skills, so M1 gives 0.5 and P gives 1.25.
    /// </summary>
    public static double ClassSkillK(int level, int maxLevel) =>
        SkillPowerByLevel[Math.Clamp(level, 0, SkillPowerByLevel.Length - 1)] * maxLevel / 100.0;

    /// <summary>
    /// Skill power (percent) per skill level 0..40, from the original server's <c>locale</c> table in the
    /// common database (key <c>SKILL_POWER_BY_LEVEL</c>, the same for every job).
    /// </summary>
    // ponytail: constant, load it from data if a server ever needs a different table
    private static ReadOnlySpan<byte> SkillPowerByLevel =>
    [
        0, 5, 6, 8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40,
        50, 52, 54, 56, 58, 60, 63, 66, 69, 72,
        82, 85, 88, 91, 94, 98, 102, 106, 110, 115,
        125
    ];
}
