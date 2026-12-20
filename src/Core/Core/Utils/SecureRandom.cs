using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace QuantumCore.Core.Utils;

/// <summary>
/// A <see cref="Random"/> drawing from <see cref="RandomNumberGenerator"/>, like <see cref="CoreRandom"/>: the game's
/// dice (drops, damage, AI) stay unpredictable to players in production, while tests pass a seeded
/// <see cref="Random"/> in its place. Stateless, so thread safe; allocates nothing.
/// </summary>
public sealed class SecureRandom : Random
{
    public static SecureRandom Instance { get; } = new();

#pragma warning disable CA5394 // the base's own generator is never used: every method below is overridden
    private SecureRandom()
    {
    }
#pragma warning restore CA5394

    public override int Next() => RandomNumberGenerator.GetInt32(int.MaxValue);

    public override int Next(int maxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxValue);
        return maxValue == 0 ? 0 : RandomNumberGenerator.GetInt32(maxValue);
    }

    public override int Next(int minValue, int maxValue)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minValue, maxValue);
        return minValue == maxValue ? minValue : RandomNumberGenerator.GetInt32(minValue, maxValue);
    }

    public override long NextInt64() => NextInt64(0, long.MaxValue);

    public override long NextInt64(long maxValue) => NextInt64(0, maxValue);

    public override long NextInt64(long minValue, long maxValue)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minValue, maxValue);
        var range = (ulong)(maxValue - minValue);
        if (range <= 1)
        {
            return minValue;
        }

        // rejection sampling over the smallest power of two above the range: no modulo bias
        var mask = ulong.MaxValue >> System.Numerics.BitOperations.LeadingZeroCount(range - 1);
        Span<ulong> sample = stackalloc ulong[1];
        do
        {
            RandomNumberGenerator.Fill(MemoryMarshal.AsBytes(sample));
            sample[0] &= mask;
        } while (sample[0] >= range);

        return minValue + (long)sample[0];
    }

    public override double NextDouble() => Sample();

    public override float NextSingle() => (float)RandomNumberGenerator.GetInt32(1 << 24) / (1 << 24);

    public override void NextBytes(byte[] buffer) => RandomNumberGenerator.Fill(buffer);

    public override void NextBytes(Span<byte> buffer) => RandomNumberGenerator.Fill(buffer);

    // [0, 1) with 53 random bits, as Random does
    protected override double Sample() => (double)(NextInt64(0, 1L << 53)) / (1L << 53);
}
