using AwesomeAssertions;
using QuantumCore.Game.PlayerUtils;
using Xunit;

namespace Game.Tests;

public sealed class PotionRulesTests
{
    [Theory]
    [InlineData(100, 0, 100)]
    [InlineData(100, 30, 130)]
    [InlineData(100, -20, 80)]
    public void Instant_AddsThePotionBonus(int value, int bonus, long expected) =>
        Potions.Instant(value, bonus).Should().Be(expected);

    [Theory]
    [InlineData(300, 0, 300)]
    [InlineData(300, 50, 450)]
    [InlineData(300, 500, 600)] // the bonus counts up to +100 %
    public void Pool_CapsThePotionBonus(int value, int bonus, long expected) =>
        Potions.Pool(value, bonus).Should().Be(expected);

    [Theory]
    [InlineData(1000, 2000, 140)] // 7 % of 2000
    [InlineData(50, 2000, 50)] // what is left
    [InlineData(1000, 10, 1)] // a tiny maximum still pays out
    public void Step_IsAtMostSevenPercentOfTheMaximum(long pool, long max, long expected) =>
        Potions.Step(pool, max).Should().Be(expected);
}
