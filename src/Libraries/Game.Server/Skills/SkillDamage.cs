using QuantumCore.API.Game.Types.Skills;

#pragma warning disable CA5394 // the DI's Random: SecureRandom (crypto) in production, a fixed one in tests

namespace QuantumCore.Game.Skills;

/// <summary>
/// The arithmetic of a skill's hit after its formula: pure functions of numbers (no entity, no clock), so each rule has
/// a table of cases. The entities only supply the numbers.
/// </summary>
internal static class SkillDamage
{
    /// <summary>A hit under 3 is a scratch of 1 to 5, whatever the hit was</summary>
    internal static int BattleDamage(int damage, Random random) => damage < 3 ? random.Next(1, 6) : damage;

    /// <summary>
    /// The victims around the one the skill was used on take less: the table's multiplier, the fraction cut off
    /// </summary>
    internal static int Around(int damage, bool main, double adjust) => main ? damage : (int)(damage * adjust);

    /// <summary>
    /// What the victim's resistance and defence leave of the hit by the skill's kind: a melee skill takes the weapon's
    /// resistance and then the defence (unless it pierces); a range skill the resistance to bows; a magic one the
    /// resistance to magic (its attack bonus is the caller's, before this); the others nothing.
    /// </summary>
    internal static int Mitigate(int damage, ESkillType kind, int resistance, int defence, bool ignoreDefence) =>
        kind switch
        {
            ESkillType.MELEE => Resisted(damage, resistance) - (ignoreDefence ? 0 : defence),
            ESkillType.RANGE or ESkillType.MAGIC => Resisted(damage, resistance),
            _ => damage
        };

    /// <summary>The damage less <paramref name="percent"/> %, in the original's order: times (100 - p), divided by 100</summary>
    internal static int Resisted(int damage, int percent) => (int)(damage * (100L - percent) / 100);

    /// <summary>Whether the victim already stunned or slowed takes it again: the roll is of a thousand</summary>
    internal static bool Lands(int perMille, int roll) => perMille > 0 && roll <= perMille;

    /// <summary>
    /// Whether poison takes on a victim of this level: the same level or lower always, a higher one by the table
    /// (levels of difference, from 8 up the last entry)
    /// </summary>
    internal static bool PoisonTakes(int casterLevel, int victimLevel, IReadOnlyList<int> chanceByDifference, int roll)
    {
        if (casterLevel >= victimLevel || chanceByDifference.Count == 0) return true;
        var delta = Math.Min(victimLevel - casterLevel, chanceByDifference.Count - 1);
        return roll <= chanceByDifference[delta];
    }

    /// <summary>What a skill gives back of the damage it did: a percentage under 0 gives nothing (it never takes)</summary>
    internal static int AbsorbShare(int dealt, int percent) => (int)(Math.Max(0, dealt) * (long)Math.Max(0, percent) / 100);

    /// <summary>The poison's hit: per mille of the maximum HP, none for a rate of 0 or less</summary>
    internal static int PoisonPerTick(long maxHp, int ratePerMille) => (int)(maxHp * Math.Max(0, ratePerMille) / 1000);

    /// <summary>
    /// The multiplier of the ambush: from behind (the angle between the two where they face is under the limit) or from
    /// the side, with the dagger's addition. 
    /// </summary>
    internal static double AmbushAdjust(double angleBetweenFacing, bool dagger, int behindAngle, double behind,
        double other, double daggerAddition) =>
        (angleBetweenFacing < behindAngle ? behind : other) + (dagger ? daggerAddition : 0);

    /// <summary>The degrees between two facings, 0 to 180</summary>
    internal static double AngleBetween(double a, double b)
    {
        var delta = Math.Abs(a - b) % 360;
        return delta > 180 ? 360 - delta : delta;
    }
}
