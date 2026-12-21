using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// The damage of the attack skills (S2-11): a hit that is an attack packet or the cast itself counts only after the
/// skill was used, and does what the table's formula says, on the victims the skill reaches
/// </summary>
public sealed class SkillDamageTests(TestServer server) : IClassFixture<TestServer>
{
    private async Task<(HeadlessClient Bot, PlayerEntity Player)> WarriorAsync(string name, CancellationToken ct)
    {
        var (bot, _) = await server.EnterGameAsync(name.ToLowerInvariant(), name, ct,
            EPlayerClassGendered.WARRIOR_MALE);
        var player = (PlayerEntity)server.Player(name);
        await server.OnTheTickAsync(() =>
        {
            player.SetPoint(EPoint.LEVEL, 30);
            player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);
            player.Skills.SetLevel(ESkill.THREE_WAY_CUT, ESkillLevel.NORMAL17);
            player.Skills.SetLevel(ESkill.SWORD_SPIN, ESkillLevel.NORMAL17);
        });
        return (bot, player);
    }

    private async Task<MonsterEntity> DogAsync(HeadlessClient bot, PlayerEntity player, int dx, int dy,
        CancellationToken ct)
    {
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + dx, player.PositionY + dy);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        return dog;
    }

    [Fact]
    public async Task Skill_UsedAndAimed_KillsAMonsterWithItsHitsAndNotWithoutBeingUsedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Golpista", ct);
        await using var _ = bot;
        var dog = await DogAsync(bot, player, 100, 0, ct);

        // a skill's hit with no use before it is nothing
        await bot.SendAsync(new Attack { Vid = dog.Vid, SkillMotion = ESkill.THREE_WAY_CUT }, ct);
        await bot.SyncAsync(ct);
        dog.Health.Should().Be((int)dog.Proto.Hp);

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.THREE_WAY_CUT, TargetVid = (int)dog.Vid }, ct);
        for (var i = 0; i < 4 && !dog.Dead; i++) // a fourth packet on the same victim is over the 3 of the skill
        {
            await bot.SendAsync(new Attack { Vid = dog.Vid, SkillMotion = ESkill.THREE_WAY_CUT }, ct);
            await bot.SyncAsync(ct);
        }

        dog.Dead.Should().BeTrue("400 a hit is over the dog's HP");
    }

    [Fact]
    public async Task Skill_AroundItsUser_HitsThreeAndOnlyThoseInRangeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Giratorio", ct);
        await using var _ = bot;
        var near = new[] { await DogAsync(bot, player, 100, 0, ct), await DogAsync(bot, player, -150, 50, ct),
            await DogAsync(bot, player, 0, 200, ct) };
        var far = await DogAsync(bot, player, 900, 0, ct);

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWORD_SPIN, TargetVid = 0 }, ct);
        await bot.SyncAsync(ct);

        foreach (var dog in near) dog.Health.Should().BeLessThan((int)dog.Proto.Hp);
        far.Health.Should().Be((int)far.Proto.Hp);
    }
    [Fact]
    public async Task Poison_HurtsOnTheTickUntilItsHitsAreUp_AndAMonsterIsPoisonedOnlyOnceAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Venenoso", ct);
        await using var _ = bot;
        var dog = await DogAsync(bot, player, 100, 0, ct);
        var hp = dog.Health;
        var started = false;
        var again = false;
        await server.OnTheTickAsync(() =>
        {
            started = dog.StartDamageOverTime(EDamageType.POISON, player, 5, 3, TimeSpan.FromMilliseconds(100));
            again = dog.StartDamageOverTime(EDamageType.POISON, player, 5, 3, TimeSpan.FromMilliseconds(100));
        });
        started.Should().BeTrue();
        again.Should().BeFalse("one poison at a time");

        await TestServer.WaitUntilAsync(() => Task.FromResult(!dog.IsPoisoned), "the poison to end", ct);
        dog.Health.Should().Be(hp - 15, "3 hits of 5");
    }

    [Fact]
    public async Task Stun_HoldsTheMonsterStillAndEndsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Atordoador", ct);
        await using var _ = bot;
        var dog = await DogAsync(bot, player, 100, 0, ct);
        await server.OnTheTickAsync(() => dog.StartStun(TimeSpan.FromMilliseconds(300)));
        dog.IsStunned.Should().BeTrue();
        await TestServer.WaitUntilAsync(() => Task.FromResult(!dog.IsStunned), "the stun to end", ct);
    }
}
