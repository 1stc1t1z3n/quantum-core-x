namespace Game.Tests;

/// <summary>
/// The game's dice chosen by the test (S1-81): every Next(min, maxExclusive) and NextInt64(min, maxExclusive) asks
/// <paramref name="roll"/>, which gets the range and returns the value (in the range, as Random would).
/// </summary>
internal sealed class FixedRandom(Func<long, long, long> roll) : Random
{
    /// <summary>Every roll at the bottom of its range: every 1-in-N chance hits</summary>
    public static FixedRandom Lowest { get; } = new((min, _) => min);

    /// <summary>Every roll at the top of its range: no 1-in-N chance hits</summary>
    public static FixedRandom Highest { get; } = new((_, max) => max - 1);

    public override int Next(int minValue, int maxValue) => (int)roll(minValue, maxValue);
    public override int Next(int maxValue) => Next(0, maxValue);
    public override long NextInt64(long minValue, long maxValue) => roll(minValue, maxValue);
}
