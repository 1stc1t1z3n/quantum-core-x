using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Game.Extensions;
using QuantumCore.Tests;

namespace Game.Tests;

/// <summary>
/// S2-02: Game:TickRate changes how often the world is updated, never how fast the game goes: the same scenario at the
/// default rate, at 50 Hz and at the lowest, with the same numbers expected.
/// </summary>
public class TickRateTests
{
    public static readonly TheoryData<int> Rates = [100, 50, GameOptions.MinTickRate];

    [Theory]
    [InlineData(24)]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task ARateOutOfRange_StopsTheStartAsync(int rate)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Game:TickRate"] = $"{rate}" }).Build();
        await using var services = new ServiceCollection().AddSingleton<IConfiguration>(config).AddGameOptions()
            .BuildServiceProvider();

        var start = async () => await services.GetRequiredService<IAsyncStartupValidator>()
            .ValidateAsync(TestContext.Current.CancellationToken);

        await start.Should().ThrowAsync<OptionsValidationException>()
            .WithMessage("*Game:TickRate must be between 25 and 100*");
    }

    /// <summary>
    /// HP and SP every 3 s. Each interval lasted up to a tick more (3.01 s at 100 Hz, 3.04 at 25), so the slower the
    /// tick, the less a player got back.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rates))]
    public void Regeneration_EveryThreeSeconds(int rate)
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        player.AddAffect(300, EApplyType.MAX_HP, 1_000_000, 0, 0, 0);
        player.AddAffect(301, EApplyType.MAX_SP, 1_000_000, 0, 0, 0);
        (player.Health, player.Mana) = (1, 1);
        int hp = 0, sp = 0;

        // some ticks come 3 ms late and the next one on time, as in a real server
        for (int i = 0, ticks = 601 * rate; i < ticks; i++)
        {
            var (health, mana) = (player.Health, player.Mana);
            world.ServerTick(1000d / rate + (i % 2 == 0 ? 3 : -3));
            if (player.Health > health) hp++;
            if (player.Mana > mana) sp++;
            if (hp % 10 == 9) (player.Health, player.Mana) = (1, 1); // never full
        }

        (hp, sp).Should().Be((200, 200));
    }

    [Fact]
    public void Regeneration_AfterALongPause_ComesOnce()
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        player.AddAffect(300, EApplyType.MAX_HP, 1_000_000, 0, 0, 0);
        player.Health = 1;
        world.ServerTick(10);

        world.ServerTick(60_000);
        var once = player.Health;
        for (var i = 0; i < 299; i++) world.ServerTick(10);

        once.Should().BeGreaterThan(1);
        player.Health.Should().Be(once, "the next one is 3 s after the pause");
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void AMonsterHits_EveryTwoSeconds(int rate)
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (mob, player, packets) = (world.Monsters[0], world.Players[0], world.Connections[0].Packets = []);
        for (var i = 0; i < 2 * rate; i++) world.ServerTick(1000d / rate); // the walk of the setup ends
        player.Health = int.MaxValue;
        player.Move(mob.PositionX + 50, mob.PositionY);
        mob.Target = player;
        packets.Clear();

        for (var i = 0; i < 59 * rate; i++) world.ServerTick(1000d / rate);

        packets.OfType<CharacterMoveOut>()
            .Count(p => p.Vid == mob.Vid && p.MovementType == CharacterMovementType.ATTACK)
            .Should().Be(30);
    }

    /// <summary>
    /// A walk with a new goal every 200 ms, as a player's (every 300 ms) and a chasing monster's. Each goal started
    /// from where the last tick left it: 5 % of the walk was lost at 100 Hz and 20 % at 25.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rates))]
    public void AWalkWithANewGoalOften_GoesAtItsSpeed(int rate)
    {
        using var world = new TickWorld(mobs: 1, players: 0, spreadMobs: true); // spreadMobs: 500 units a second
        var clock = world.Get<ServerClock>();
        var period = TimeSpan.FromSeconds(1) / rate;
        var mob = world.Monsters[0];
        mob.Behaviour = null;
        for (var i = 0; i < 2 * rate; i++) world.ServerTick(period.TotalMilliseconds);
        var from = mob.PositionX;

        for (var goal = 0; goal < 50; goal++)
        {
            // on the next tick, before the move of that tick: as the AI and the packets do
            mob.Goto(from + 1000 + goal * 100, mob.PositionY, clock.Advance(world.Now, period));
            for (var i = 0; i < rate / 5; i++) world.ServerTick(period.TotalMilliseconds);
        }

        // 10 s, of which the first tick only starts it; each goal drops less than a unit
        (mob.PositionX - from).Should().BeInRange(5000 - (int)(500 * period.TotalSeconds) - 50, 5000);
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void AnAffect_LastsItsTimeAndDrainsEverySecond(int rate)
    {
        using var world = new TickWorld(mobs: 0, players: 1);
        var player = world.Players[0];
        player.Mana = 10_000; // far above the maximum: no regeneration
        player.AddAffect(300, EApplyType.STR, 1, 1, 10, 0);
        player.AddAffect(301, EApplyType.STR, 1, 2, 10, 7);

        for (var i = 0; i < 10 * rate - 1; i++) world.ServerTick(1000d / rate);
        player.AffectFlags.Should().Be(3);
        player.Mana.Should().Be(10_000 - 9 * 7);
        world.ServerTick(1000d / rate);

        player.AffectFlags.Should().Be(0);
        player.Mana.Should().Be(10_000 - 10 * 7);
    }

    [Theory]
    [MemberData(nameof(Rates))]
    public void ADeadMonster_IsBackAfterItsCorpseAndItsRespawnTime(int rate)
    {
        using var world = new TickWorld(mobs: 1, players: 0);
        world.ServerTick(1000d / rate);
        var mob = world.Monsters[0];
        mob.Group!.SpawnPoint!.RespawnTime = 10;

        mob.Die();
        var ticks = 0;
        do
        {
            world.ServerTick(1000d / rate);
            ticks++;
        } while (world.Monsters.All(m => m == mob) && ticks < 20 * rate);

        // 5 s of corpse and 10 s, and the ticks that see the death and the corpse off
        (ticks - 15 * rate).Should().BeInRange(0, 2);
    }

    /// <summary>The attack speed check sees the hits when their tick runs them: the fastest legit pace passes at any rate</summary>
    [Theory]
    [MemberData(nameof(Rates))]
    public void ThePaceOfAPlayersHits_IsJudgedTheSame(int rate)
    {
        using var world = new TickWorld(mobs: 1, players: 1);
        var (mob, player) = (world.Monsters[0], world.Players[0]);
        player.AttackSpeed = 170; // the limit; bare-handed, 1000 ms a hit at 100
        player.AttackInterval().Should().Be(243);

        Refused(everyMs: 1000 * 100 / 170, hits: 100).Should().Be(0);
        Refused(everyMs: 120, hits: 20).Should().Be(20); // twice as fast as the limit (the first: after a legit one)

        int Refused(int everyMs, int hits)
        {
            var (refused, now) = (0, 0d);
            for (var hit = 1; hit <= hits; hit++)
            {
                for (; now < hit * everyMs; now += 1000d / rate) world.ServerTick(1000d / rate);
                if (player.IsSpeedHack(mob)) refused++;
            }

            return refused;
        }
    }
}
