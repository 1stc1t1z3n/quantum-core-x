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

    // a bad value or bonus heals nothing and a huge one is capped: no negative heal reaches the guards
    [Theory]
    [InlineData(-100, 0)]
    [InlineData(100, -500)]
    [InlineData(int.MinValue, int.MinValue)]
    public void NegativeValuesOrBonuses_HealNothing(int value, int bonus)
    {
        Potions.Instant(value, bonus).Should().Be(0);
        Potions.Pool(value, bonus).Should().Be(0);
    }

    [Fact]
    public void HugeValues_AreCapped()
    {
        Potions.Instant(int.MaxValue, int.MaxValue).Should().Be(Potions.MaxHeal);
        Potions.Pool(int.MaxValue, int.MaxValue).Should().Be(Potions.MaxHeal);
        Potions.Percent(int.MaxValue, long.MaxValue / 2).Should().BeInRange(0, Potions.MaxHeal);
        Potions.Percent(-50, 1000).Should().Be(0);
    }
}
