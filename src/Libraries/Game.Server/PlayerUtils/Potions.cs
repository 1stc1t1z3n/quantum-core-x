namespace QuantumCore.Game.PlayerUtils;

/// <summary>The numbers of the healing potions (USE_POTION, USE_POTION_NODELAY) as the original</summary>
internal static class Potions
{
    public const byte USE_POTION = 0, USE_POTION_NODELAY = 11; // EUseSubTypes

    /// <summary>Most a second of a normal potion gives back, in percent of the maximum</summary>
    public const int PercentPerSecond = 7;

    /// <summary>The instant potion's absolute heal: the value and the potion bonus</summary>
    public static long Instant(int value, int potionBonus) => (long)value * (100 + potionBonus) / 100;

    /// <summary>What a normal potion adds to the pool still to heal: the potion bonus counts up to +100 %</summary>
    public static long Pool(int value, int potionBonus) => (long)value * Math.Min(200, 100 + potionBonus) / 100;

    /// <summary>What the pool gives back in one second: all of it, or 7 % of the maximum</summary>
    public static long Step(long pool, long max) => Math.Min(pool, Math.Max(1, max * PercentPerSecond / 100));
}
