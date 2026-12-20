using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

public sealed class CombatTests(TestServer server) : IClassFixture<TestServer>
{
    private const int MaxHits = 300;

    [Fact]
    public async Task AttackMonster_DealsDamageAndKillGivesExperienceAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("cacador", "Cacador", ct);
        await using var _ = bot;
        var player = server.Player("Cacador");
        var dog = await SpawnDogNextToAsync(bot, player, ct);

        var first = await bot.AttackAsync(dog.Vid, ct);
        first.Damage.Should().BePositive();
        await bot.SyncAsync(ct);
        dog.Health.Should().Be((int)dog.Proto.Hp - first.Damage);

        await KillAsync(bot, dog, first.Damage, ct);

        // the kill sends the new points; 15 XP of a level 1 dog at level 1
        var points = await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.EXPERIENCE] > 0,
            HeadlessClient.DefaultTimeout, ct);
        var experience = points.Points[(int)EPoint.EXPERIENCE];
        experience.Should().Be(dog.Proto.Experience);
        player.GetPoint(EPoint.EXPERIENCE).Should().Be(experience);
    }

    /// <summary>
    /// S1-39: the client sees each job's attack grade as the original: 2 × level + (4 × ST + 2 × the job's stat) / 3,
    /// with ST for the warrior and the sura (2 × ST), DX for the ninja, IQ for the shaman
    /// </summary>
    [Theory]
    [InlineData(EPlayerClassGendered.WARRIOR_MALE, "atkguerreiro")]
    [InlineData(EPlayerClassGendered.NINJA_FEMALE, "atkninja")]
    [InlineData(EPlayerClassGendered.SURA_MALE, "atksura")]
    [InlineData(EPlayerClassGendered.SHAMAN_FEMALE, "atkxama")]
    public async Task AttackGrade_ByTheJob_InCharacterPointsAsync(EPlayerClassGendered job, string name)
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync(name, name, ct, job);
        await using var _ = bot;
        var data = server.Player(name).Player;
        var stat = job.GetClass() switch
        {
            EPlayerClass.NINJA => data.Dx, EPlayerClass.SHAMAN => data.Iq, _ => data.St,
        };
        var expected = 2u * data.Level + (4u * data.St + 2u * stat) / 3;

        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.ATTACK_GRADE] == expected,
            HeadlessClient.DefaultTimeout, ct);
    }

    /// <summary>
    /// A dead monster stays on the map for 5 s (MonsterEntity.Update). Hitting it then must not give the XP again
    /// (S1-44: <c>Entity.Damage</c> ignores dead entities).
    /// </summary>
    [Fact]
    public async Task AttackDeadMonster_GivesNoExperienceAgainAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("necro", "Necro", ct);
        await using var _ = bot;
        var player = server.Player("Necro");
        var dog = await SpawnDogNextToAsync(bot, player, ct);
        await KillAsync(bot, dog, 0, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.EXPERIENCE] > 0,
            HeadlessClient.DefaultTimeout, ct);
        var experience = player.GetPoint(EPoint.EXPERIENCE);

        await bot.SendAsync(new Attack { Vid = dog.Vid }, ct);
        await bot.SyncAsync(ct);

        player.GetPoint(EPoint.EXPERIENCE).Should().Be(experience);
    }

    /// <summary>
    /// S2-04: a hit on a dog 2000 units away (the reach is 300) does nothing, and the same bot hits a dog next to it
    /// </summary>
    [Fact]
    public async Task AttackFromAfar_NoDamageAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("longe", "Longe", ct);
        await using var _ = bot;
        var player = server.Player("Longe");
        var far = await SpawnDogNextToAsync(bot, player, ct, 2000);

        await bot.SendAsync(new Attack { Vid = far.Vid }, ct);
        await bot.SyncAsync(ct);

        far.Health.Should().Be((int)far.Proto.Hp, "out of reach");
        var near = await SpawnDogNextToAsync(bot, player, ct);
        (await bot.AttackAsync(near.Vid, ct)).Damage.Should().BePositive();
        far.Health.Should().Be((int)far.Proto.Hp);
    }

    /// <summary>
    /// S2-04, part 2: a second hit on the same dog sent at once after the first (a speed hack) does nothing; at a
    /// player's pace (the bot's AttackInterval, over the 294 ms of a bare-handed hit) the next one lands
    /// </summary>
    [Fact]
    public async Task AttackTooFast_SecondHitDoesNothingAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("rapido", "Rapido", ct);
        await using var _ = bot;
        var player = server.Player("Rapido");
        var dog = await SpawnDogNextToAsync(bot, player, ct);

        var first = await bot.AttackAsync(dog.Vid, ct);
        first.Damage.Should().BePositive();
        var pace = bot.AttackInterval;
        bot.AttackInterval = TimeSpan.Zero;
        await bot.SendAsync(new Attack { Vid = dog.Vid }, ct);
        await bot.SyncAsync(ct);
        dog.Health.Should().Be((int)dog.Proto.Hp - first.Damage, "the second hit came too soon");

        bot.AttackInterval = pace;
        (await bot.AttackAsync(dog.Vid, ct)).Damage.Should().BePositive("at a player's pace");
    }

    /// <summary>
    /// The bot paces its hits from the server's reply, not from its own send: the server times a hit when the tick
    /// runs it, so a hit the tick ran late (here held 300 ms; in CI the first hit of a process, while the combat code
    /// compiles) made the next one, sent 400 ms after the first, look too fast (CI of #171 and #176)
    /// </summary>
    [Fact]
    public async Task AttackAfterAHitTheTickRanLate_LandsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("atrasado", "Atrasado", ct);
        await using var _ = bot;
        var dog = await SpawnDogNextToAsync(bot, server.Player("Atrasado"), ct);

        var holding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = server.OnTheTickAsync(() =>
        {
            holding.SetResult();
            Thread.Sleep(300); // the tick runs nothing else meanwhile, the hit below included
        });
        await holding.Task;
        var first = bot.AttackAsync(dog.Vid, ct);
        await held;
        (await first).Damage.Should().BePositive();

        (await bot.AttackAsync(dog.Vid, ct)).Damage.Should().BePositive("the bot waited from the first hit's reply");
    }

    private async Task<MonsterEntity> SpawnDogNextToAsync(HeadlessClient bot, IPlayerEntity player,
        CancellationToken ct, int distance = 100)
    {
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + distance, player.PositionY);
        // it joins the map, and the attack handler can find it, on the next tick
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        return dog;
    }

    /// <summary>Hits until the damage adds up to the dog's HP, then waits for its death</summary>
    private static async Task KillAsync(HeadlessClient bot, MonsterEntity dog, int damageSoFar,
        CancellationToken ct)
    {
        for (var hits = 0; damageSoFar < dog.Proto.Hp; hits++)
        {
            hits.Should().BeLessThan(MaxHits);
            damageSoFar += (await bot.AttackAsync(dog.Vid, ct)).Damage;
        }

        await bot.WaitForAsync<CharacterDead>(d => d.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        dog.Dead.Should().BeTrue();
    }
}
