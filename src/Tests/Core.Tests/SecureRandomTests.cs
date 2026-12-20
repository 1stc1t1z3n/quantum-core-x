using AwesomeAssertions;
using QuantumCore.Core.Utils;
using Xunit;

namespace Core.Tests;

public class SecureRandomTests
{
    [Theory]
    [InlineData(0L, 3L)]
    [InlineData(-5L, 5L)]
    [InlineData(1L, 1_000_000_000_001L)] // above int: the 64-bit path
    public void NextInt64_StaysInItsRangeAndReachesBothEnds(long min, long max)
    {
        var seen = new HashSet<long>();
        for (var i = 0; i < 20_000; i++)
        {
            var value = SecureRandom.Instance.NextInt64(min, max);
            value.Should().BeInRange(min, max - 1);
            seen.Add(value);
        }

        if (max - min <= 10)
        {
            seen.Should().HaveCount((int)(max - min), "every value of a small range comes up");
        }
    }

    [Fact]
    public void EmptyRanges_GiveTheMinimum()
    {
        SecureRandom.Instance.Next(7, 7).Should().Be(7);
        SecureRandom.Instance.Next(0).Should().Be(0);
        SecureRandom.Instance.NextInt64(9, 9).Should().Be(9);
        SecureRandom.Instance.NextInt64(9, 10).Should().Be(9);
    }

    [Fact]
    public void NextDouble_IsBelowOne()
    {
        for (var i = 0; i < 10_000; i++)
        {
            SecureRandom.Instance.NextDouble().Should().BeInRange(0, 1).And.NotBe(1);
        }
    }
}
