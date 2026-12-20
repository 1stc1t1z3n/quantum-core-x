using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Packets;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// F2-03: the element bonuses in a real fight. This class has its own server, where the dog has 10 000 HP and the
/// sword a fixed 40-40, so every hit is the same (no roll): the only difference between two hits is the element.
/// </summary>
public sealed class ElementTests(TestServer server) : IClassFixture<TestServer>
{
    private MonsterData Dog => server.Services.GetRequiredService<IMonsterManager>().GetMonster(TestServer.WildDog)!;

    /// <summary>
    /// "Força contra Relâmpago 20" on the worn sword: the client sees point 140, and the same hit does
    /// <c>attack × 20 / 100</c> more to the dog once it is an ATT_ELEC monster (the bonus is before the defence)
    /// </summary>
    [Fact]
    public async Task LightningBonus_TwentyPercentMoreOnAnElecMonsterAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Dog.Hp = 10_000;
        Dog.RaceFlag = 0;
        var sword = server.Services.GetRequiredService<IItemManager>().GetItem(TestServer.Sword)!;
        sword.Values[3] = sword.Values[4] = 40;
        var (bot, _) = await server.EnterGameAsync("relampago", "Relampago", ct);
        await using var _ = bot;
        var player = server.Player("Relampago");
        await server.GiveItemAsync(player, TestServer.Sword,
            i => i.Attributes[0] = new ItemAttribute((byte)EApplyType.ATTACK_BONUS_ELEC, 20));
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);
        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[140] == 20, HeadlessClient.DefaultTimeout, ct);
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);
        var defence = (int)dog.GetPoint(EPoint.DEFENCE_GRADE);

        var plain = (await bot.AttackAsync(dog.Vid, ct)).Damage;
        Dog.RaceFlag = (uint)ERaceFlags.ATTACK_ELEC;
        var elec = (await bot.AttackAsync(dog.Vid, ct)).Damage;

        plain.Should().BeGreaterThan(3, "no random 1-5 hit");
        var attack = plain + defence;
        elec.Should().Be(attack + attack * 20 / 100 - defence);
    }

    /// <summary>
    /// 50 % fire resistance on the worn sword: a fire (ATT_FIRE) dog's hit loses <c>attack × 30 × 50 / 10000</c>,
    /// 15 % of the attack before the defence; the same dog without the element hits in full
    /// </summary>
    [Fact]
    public async Task FireResistance_FireMonsterHitsFifteenPercentLessAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        Dog.Hp = 10_000;
        Dog.RaceFlag = 0;
        Dog.St = 60;
        Dog.DamageRange[0] = Dog.DamageRange[1] = 20;
        Dog.DamageMultiply = 1;
        var (bot, _) = await server.EnterGameAsync("ignifugo", "Ignifugo", ct);
        await using var _ = bot;
        var player = server.Player("Ignifugo");
        await server.GiveItemAsync(player, TestServer.Sword,
            i => i.Attributes[0] = new ItemAttribute((byte)EApplyType.RESIST_FIRE, 50));
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, HeadlessClient.DefaultTimeout,
            ct);
        await bot.SendAsync(new ItemUse { Window = slot.Window, Position = slot.Position }, ct);
        await bot.WaitForAsync<CharacterPoints>(p => p.Points[(int)EPoint.RESIST_FIRE] == 50,
            HeadlessClient.DefaultTimeout, ct);
        var defence = (int)(player.GetPoint(EPoint.DEFENCE_GRADE) * (100 + player.GetPoint(EPoint.DEFENCE_BONUS)) /
                            100);
        var dog = server.SpawnMonster(TestServer.WildDog, player.PositionX + 100, player.PositionY);
        await bot.WaitForAsync<SpawnCharacter>(s => s.Vid == dog.Vid, HeadlessClient.DefaultTimeout, ct);

        await server.OnTheTickAsync(() => dog.Target = player);
        var plain = (await bot.WaitForAsync<DamageInfo>(d => d.Vid == player.Vid, HeadlessClient.DefaultTimeout, ct))
            .Damage;
        plain.Should().BeGreaterThan(3, "no random 1-5 hit");
        var attack = plain + defence;
        var resisted = attack - attack * 15 / 100 - defence;
        resisted.Should().BeLessThan(plain);
        Dog.RaceFlag = (uint)ERaceFlags.ATTACK_FIRE;

        // a hit already worked out before the flag changed can still come; the next ones are all resisted
        for (var hits = 0; ; hits++)
        {
            hits.Should().BeLessThan(3);
            var hit = (await bot.WaitForAsync<DamageInfo>(d => d.Vid == player.Vid, HeadlessClient.DefaultTimeout,
                ct)).Damage;
            if (hit == resisted) break;
            hit.Should().Be(plain);
        }

        await server.OnTheTickAsync(() => dog.Target = null);
    }
}
