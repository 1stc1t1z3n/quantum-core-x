namespace QuantumCore.Game;

/// <summary>
/// Alignment (rank) rules of the original, in internal units (the client shows a tenth): the kill of a monster
/// (CHARACTER::Reward), the murder of a player (CHARACTER::Dead), the time played (the player save) and the
/// limits (CHARACTER::UpdateAlignment). The titles and colours are the client's, from the value it is sent.
/// </summary>
public static class AlignmentRules
{
    public const int Min = -200000;
    public const int Max = 200000;

    /// <summary>What a player loses for killing a player of his empire outside a duel</summary>
    public const int MurderPenalty = -20000;

    /// <summary>Unique items of the original (unique_item.h): faster alignment by kill and by time</summary>
    public const uint FasterByKillItem = 70051;
    public const uint FasterByTimeItem = 70050;

    /// <summary>PARTY_DEFAULT_RANGE: the party members this close to the murderer share the penalty</summary>
    public const int PartyRange = 5000;

    public static int Clamp(long value) => (int)Math.Clamp(value, Min, Max);

    /// <summary>
    /// A monster killed: nothing if it is more than 10 levels below the killer; 7 for a negative alignment (14
    /// with the item 70051), 2 otherwise.
    /// </summary>
    public static int MonsterKill(int monsterLevel, int killerLevel, int alignment, bool fasterItem)
    {
        if (monsterLevel - killerLevel < -10) return 0;
        if (alignment >= 0) return 2;
        return fasterItem ? 14 : 7;
    }

    /// <summary>
    /// Whether killing this player costs alignment: same empire, not a duel (nor guild war, arena or the
    /// three-way war, which we do not have yet), a victim that is not in killer mode and has no negative alignment.
    /// </summary>
    public static bool IsMurder(bool sameEmpire, bool duel, int victimAlignment) =>
        sameEmpire && !duel && victimAlignment >= 0;

    /// <summary>
    /// The chance, in the original's roll (number(1, 100) &lt; chance), that a murder costs nothing: 33 for a killer
    /// with no negative alignment, 20 for one with a negative alignment (the locale rule of the European servers).
    /// </summary>
    public static int NoPenaltyChance(int killerAlignment) => killerAlignment >= 0 ? 33 : 20;

    /// <summary>The original's roll: <paramref name="roll"/> is 1 to 100</summary>
    public static bool Spared(int roll, int killerAlignment) => roll < NoPenaltyChance(killerAlignment);

    /// <summary>
    /// Each party member near the murderer (the murderer counts) loses the same share, rounded towards zero like
    /// the original's int division.
    /// </summary>
    public static int PartyShare(int members) => members <= 1 ? MurderPenalty : MurderPenalty / members;

    /// <summary>
    /// Whole minutes played: 5 a minute; 60 for a negative alignment (120 with the item 70050). Nothing in a
    /// peace zone (BAN_PK).
    /// </summary>
    public static int PlayTime(int minutes, int alignment, bool fasterItem, bool peaceZone)
    {
        if (minutes <= 0 || peaceZone) return 0;
        var perMinute = alignment >= 0 ? 5 : fasterItem ? 120 : 60;
        return Clamp((long)perMinute * minutes);
    }
}
