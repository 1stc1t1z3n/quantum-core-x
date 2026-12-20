using AwesomeAssertions;
using QuantumCore.Game.World.Entities;

namespace Game.Tests;

/// <summary>
/// S1-39: the attack grade as the original (CHARACTER::ComputePoints), worked out by hand: 2 × level + the stat
/// attack (4·ST + 2·job stat) / 3, at least 2·ST when mounted, + attack × horse level / 30 (/ 60 for a sura of skill
/// group 1) when mounted, + the attack grade bonus
/// </summary>
public class AttackGradeTests
{
    [Theory]
    // level, ST, job stat (ST, DX or IQ), bonus -> attack grade, on foot
    [InlineData(10u, 20u, 20u, 0, 60u)] // warrior/sura: 20 + (80 + 40) / 3 = 20 + 40
    [InlineData(10u, 20u, 20u, 30, 90u)] // the bonus adds
    [InlineData(50u, 30u, 60u, 0, 180u)] // ninja (DX 60): 100 + (120 + 120) / 3 = 100 + 80
    [InlineData(50u, 31u, 10u, 0, 148u)] // ninja (DX 10): 100 + (124 + 20) / 3 = 100 + 48, below 2·ST on foot
    [InlineData(90u, 10u, 90u, 0, 253u)] // shaman (IQ 90): 180 + (40 + 180) / 3 = 180 + 73 (truncated)
    [InlineData(1u, 1u, 1u, -10, 0u)] // a negative bonus never takes it below 0
    public void OnFoot(uint level, uint st, uint jobStat, int bonus, uint expected) =>
        PlayerEntity.AttackGrade(level, st, jobStat, bonus).Should().Be(expected);

    [Theory]
    // level, ST, job stat, horse level, sura of group 1 -> attack grade, mounted
    [InlineData(50u, 31u, 10u, 0u, false, 162u)] // stat attack 48 raised to 2·ST = 62: 100 + 62
    [InlineData(50u, 30u, 60u, 0u, false, 180u)] // 80 is already above 2·ST = 60: unchanged
    [InlineData(50u, 30u, 60u, 15u, false, 270u)] // 180 + 180 × 15 / 30 = 180 + 90
    [InlineData(50u, 30u, 30u, 15u, true, 200u)] // a sura of group 1: 160 + 160 × 15 / 60 = 160 + 40
    [InlineData(50u, 30u, 30u, 7u, false, 197u)] // 160 + 160 × 7 / 30 = 160 + 37 (truncated)
    public void Mounted(uint level, uint st, uint jobStat, uint horseLevel, bool suraGroup1, uint expected) =>
        PlayerEntity.AttackGrade(level, st, jobStat, 0, mounted: true, horseLevel, suraGroup1).Should().Be(expected);
}
