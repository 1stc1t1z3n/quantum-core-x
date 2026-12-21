namespace QuantumCore.Game.PlayerUtils;

/// <summary>The numbers of the healing potions: the normal one and the quick one</summary>
internal static class Potions
{
    public const byte USE_POTION = 0, USE_POTION_NODELAY = 11; // EUseSubTypes

    /// <summary>Most a second of a normal potion gives back, in percent of the maximum</summary>
    public const int PercentPerSecond = 7;

    /// <summary>Most a potion heals in one use: a bad value or bonus (negative, huge) never goes past it or below 0</summary>
    public const long MaxHeal = int.MaxValue;

    /// <summary>The instant potion's absolute heal: the value and the potion bonus</summary>
    public static long Instant(int value, int potionBonus) =>
        Math.Clamp((long)value * Math.Max(0, 100 + (long)potionBonus) / 100, 0, MaxHeal);

    /// <summary>A heal in percent of the maximum</summary>
    public static long Percent(int percent, long max) => Math.Clamp(percent * max / 100, 0, MaxHeal);

    /// <summary>What a normal potion adds to the pool still to heal: the potion bonus counts up to +100 %</summary>
    public static long Pool(int value, int potionBonus) =>
        Math.Clamp((long)value * Math.Clamp(100 + (long)potionBonus, 0, 200) / 100, 0, MaxHeal);

    /// <summary>What the pool gives back in one second: all of it, or 7 % of the maximum</summary>
    public static long Step(long pool, long max) => Math.Min(pool, Math.Max(1, max * PercentPerSecond / 100));
}
