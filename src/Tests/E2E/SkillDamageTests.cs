using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.Game.Extensions;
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
public sealed class SkillDamageTests(TestServer server) : IClassFixture<TestServer>, IAsyncLifetime
{
    // the world is shared by the tests of the class and every player starts at the same place: the monsters of a test
    // would be victims of the area skills of the next
    private readonly List<MonsterEntity> _spawned = [];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync() =>
        await server.OnTheTickAsync(() =>
        {
            foreach (var dog in _spawned) dog.Map?.DespawnEntity(dog);
        });

    private async Task<(HeadlessClient Bot, PlayerEntity Player)> WarriorAsync(string name, CancellationToken ct,
        ESkillGroup group = ESkillGroup.BRANCH_A)
    {
        var (bot, _) = await server.EnterGameAsync(name.ToLowerInvariant(), name, ct,
            EPlayerClassGendered.WARRIOR_MALE);
        var player = (PlayerEntity)server.Player(name);
        await server.OnTheTickAsync(() =>
        {
            player.SetPoint(EPoint.LEVEL, 30);
            player.Skills.SetSkillGroup(group);
            player.Skills.SetLevel(ESkill.THREE_WAY_CUT, ESkillLevel.NORMAL17);
            player.Skills.SetLevel(ESkill.SWORD_SPIN, ESkillLevel.NORMAL17);
            player.Skills.SetLevel(ESkill.SHOCKWAVE, ESkillLevel.NORMAL17);
            player.Skills.SetLevel(ESkill.DASH, ESkillLevel.NORMAL17);
        });
        return (bot, player);
    }

    private async Task<MonsterEntity> DogAsync(HeadlessClient bot, PlayerEntity player, int dx, int dy,
        CancellationToken ct)
    {
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + dx, player.PositionY + dy);
        _spawned.Add(dog);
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
    [Fact]
    public async Task AreaSkill_CountsEveryVictimAround_NotOnlyTheOneOfThePacketAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Onda", ct, ESkillGroup.BRANCH_B);
        await using var _ = bot;
        var dogs = new[] { await DogAsync(bot, player, 100, 0, ct), await DogAsync(bot, player, 120, 40, ct),
            await DogAsync(bot, player, 140, -40, ct) };
        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SHOCKWAVE, TargetVid = (int)dogs[0].Vid }, ct);
        await bot.SendAsync(new Attack { Vid = dogs[0].Vid, SkillMotion = ESkill.SHOCKWAVE }, ct);
        await bot.SyncAsync(ct);
        var after = dogs.Select(d => d.Health).ToArray();
        after.Should().OnlyContain(h => h < (int)dogs[0].Proto.Hp, "the splash reached all three");

        // a packet on the others is each one's second hit of this cast: nothing lands, whoever the packet is for
        foreach (var dog in dogs.Skip(1))
        {
            await bot.SendAsync(new Attack { Vid = dog.Vid, SkillMotion = ESkill.SHOCKWAVE }, ct);
        }

        await bot.SyncAsync(ct);
        dogs.Select(d => d.Health).Should().Equal(after);
    }

    [Fact]
    public async Task Skill_WithoutMaxHit_HasACapAndNotAnUnlimitedCastAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Tecto", ct, ESkillGroup.BRANCH_B);
        await using var _ = bot;
        var dogs = new List<MonsterEntity>();
        for (var i = 0; i < 15; i++) dogs.Add(await DogAsync(bot, player, 100 + i * 5, 0, ct));
        var cap = server.Services.GetRequiredService<IOptions<GameOptions>>().Value.Skills.DefaultMaxHit;

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SHOCKWAVE, TargetVid = (int)dogs[0].Vid }, ct);
        await bot.SendAsync(new Attack { Vid = dogs[0].Vid, SkillMotion = ESkill.SHOCKWAVE }, ct);
        await bot.SyncAsync(ct);

        dogs.Count(d => d.Health < (int)d.Proto.Hp).Should().Be(cap, "the hits of a cast with no MaxHit are the default");
    }

    [Fact]
    public async Task Poison_WhoPutItOnLeft_EndsWithNoCreditAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Fugitivo", ct);
        var dog = await DogAsync(bot, player, 100, 0, ct);
        var hp = dog.Health;
        await server.OnTheTickAsync(() =>
            dog.StartDamageOverTime(EDamageType.POISON, player, 5, 20, TimeSpan.FromMilliseconds(200)));
        await bot.DisposeAsync(); // out of the game
        await TestServer.WaitUntilAsync(() => Task.FromResult(server.World.GetPlayer("Fugitivo") is null),
            "the poisoner to leave", ct);

        await TestServer.WaitUntilAsync(() => Task.FromResult(!dog.IsPoisoned), "the poison to end", ct);
        dog.Health.Should().BeGreaterThan(hp - 5 * 20, "it did not go on to its 20 hits");
        dog.Dead.Should().BeFalse();
    }

    [Fact]
    public async Task Cooldown_StillRunning_GoesOnAfterARelogAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Esperante", ct);
        var accountId = player.Player.AccountId;
        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.SWORD_SPIN, TargetVid = 0 }, ct); // 60 s of wait
        await bot.SyncAsync(ct);
        await bot.DisposeAsync();
        await TestServer.WaitUntilAsync(async () =>
            server.World.GetPlayer("Esperante") is null && await server.Services.GetRequiredService<ICacheManager>()
                .Shared.ExistsAsync($"account:token:{accountId}") == 0, "the player saved and left", ct);

        var (again, _) = await server.EnterGameAsync("esperante", "Esperante", ct, EPlayerClassGendered.WARRIOR_MALE);
        await using var __ = again;
        var relogged = (PlayerEntity)server.Player("Esperante");
        var used = true;
        await server.OnTheTickAsync(() => used = relogged.Skills.UseActiveSkill(ESkill.SWORD_SPIN));
        used.Should().BeFalse("the 60 s were not over");
    }

    [Fact]
    public async Task ChargeSkill_FirstUseMakesItsUserFast_UsedAgainOnAVictimItHitsAndTheSpeedGoesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Investida", ct);
        await using var _ = bot;
        var dog = await DogAsync(bot, player, 100, 0, ct);

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.DASH, TargetVid = 0 }, ct);
        await bot.SyncAsync(ct);
        player.HasAffect((uint)ESkill.DASH).Should().BeTrue("the first use is the run-up");
        dog.Health.Should().Be((int)dog.Proto.Hp, "and hurts nobody");

        // a packet of the skill's hits is no way to hurt with it
        await bot.SendAsync(new Attack { Vid = dog.Vid, SkillMotion = ESkill.DASH }, ct);
        await bot.SyncAsync(ct);
        dog.Health.Should().Be((int)dog.Proto.Hp);

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.DASH, TargetVid = (int)dog.Vid }, ct);
        await bot.SyncAsync(ct);
        dog.Health.Should().BeLessThan((int)dog.Proto.Hp);
        player.HasAffect((uint)ESkill.DASH).Should().BeFalse("the hit ends the run-up");
    }

    [Fact]
    public async Task ChargeSkill_UsedOnAVictimFromTheStart_RunsAndHitsInOneAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, player) = await WarriorAsync("Investida2", ct);
        await using var _ = bot;
        var dog = await DogAsync(bot, player, 100, 0, ct);

        await bot.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.DASH, TargetVid = (int)dog.Vid }, ct);
        await bot.SyncAsync(ct);

        dog.Health.Should().BeLessThan((int)dog.Proto.Hp);
        player.HasAffect((uint)ESkill.DASH).Should().BeFalse();
    }
}
