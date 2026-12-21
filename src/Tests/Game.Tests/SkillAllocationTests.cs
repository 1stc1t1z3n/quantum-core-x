using AwesomeAssertions;
using Microsoft.Extensions.FileProviders;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.Game;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// The hot path of an area skill (CLAUDE.md rule 5): ten victims in range, one use. What the hit itself allocates
/// (the formula, the checks, the victim list) is nothing; what is counted is the packets the damage sends, as for any hit.
/// </summary>
[Collection(nameof(TickAllocationTests))]
public class SkillAllocationTests
{
    // a spin around its user, a fixed 300 on every victim within 5000, 10 at most, no cooldown
    private const string Table =
        "32\tFastAttack\t1\t1\t40\t0\tNONE\t-300\t0\t0\t0\t0\t-300\t0\tATTACK,SELF_ONLY,SPLASH\t\tNONE\t0\t0\t\t0\t0\tMELEE\t10\t1\t0\t5000\n";

    [Fact]
    public async Task AreaSkillOnTenVictims_AllocatesNoMoreThanItsPacketsAsync()
    {
        var root = Directory.CreateTempSubdirectory("qc-skills-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(root, "skilltable.txt"), Table, TestContext.Current.CancellationToken);
            using var files = new PhysicalFileProvider(root);
            using var world = new TickWorld(mobs: 10, players: 1, data: files);
            await ((SkillManager)world.Get<ISkillManager>()).LoadAsync(TestContext.Current.CancellationToken);
            var player = world.Players[0];
            player.SetPoint(QuantumCore.API.Game.Types.Entities.EPoint.LEVEL, 30);
            player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);
            player.Skills.SetLevel(ESkill.FAST_ATTACK, ESkillLevel.NORMAL17);
            player.Health = int.MaxValue;
            var mobs = world.Monsters;
            foreach (var mob in mobs) mob.Health = long.MaxValue / 2; // none dies

            var healthBefore = mobs.Sum(m => (double)m.Health);
            bool Use() => player.Skills.UseActiveSkill(ESkill.FAST_ATTACK);
            for (var i = 0; i < 200; i++) Use().Should().BeTrue(); // warm up: the JIT, the lists and the pools
            mobs.Sum(m => (double)m.Health).Should().BeLessThan(healthBefore, "the skill hits");

            const int Uses = 500;
            var allocated = TickAllocationTests.AllocatedWithoutGc(() =>
            {
                for (var i = 0; i < Uses; i++) Use();
            });
            Console.WriteLine($"area skill, 10 victims: {(double)allocated / Uses:F0} B a use ({(double)allocated / Uses / 10:F1} B a hit)");
            (allocated / Uses / 10).Should().BeLessThan(48, "a hit allocates what its packets cost, not its arithmetic");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
