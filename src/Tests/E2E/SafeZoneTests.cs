using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// A zone without PvP (the map attribute NON_PVP): a duel that was accepted still lands no hit when either player
/// stands in it, and the attacker is told, not on every hit.
/// </summary>
public sealed class SafeZoneTests
{
    private const int ZoneStartX = TestServer.StartX + 100; // everything east of this is a zone without PvP
    private const string Notice = "Zona segura: aqui não podes atacar outros jogadores.";

    private sealed class Zone : IMapAttributeProvider
    {
        public Task<IMapAttributeSet?> GetAttributesAsync(string mapName, Coordinates position, uint mapWidth,
            uint mapHeight, CancellationToken cancellationToken = default) =>
            Task.FromResult<IMapAttributeSet?>(new Set());

        private sealed class Set : IMapAttributeSet
        {
            public EMapAttributes GetAttributesAt(Coordinates coords) =>
                coords.X >= ZoneStartX ? EMapAttributes.NON_PVP : EMapAttributes.NONE;
        }
    }

    private static async Task<(TestServer Server, HeadlessClient Red, HeadlessClient Blue, PlayerEntity RedPlayer,
        PlayerEntity BluePlayer)> DuelAsync(string tag, CancellationToken ct,
        EPlayerClassGendered job = EPlayerClassGendered.SURA_MALE)
    {
        var server = new TestServer
        {
            ReplaceServices = services =>
            {
                services.RemoveAll<IMapAttributeProvider>();
                services.AddSingleton<IMapAttributeProvider, Zone>();
            }
        };
        await server.InitializeAsync();
        var (red, _) = await server.EnterGameAsync("zr" + tag, "Zr" + tag, ct, job);
        var (blue, _) = await server.EnterGameAsync("zb" + tag, "Zb" + tag, ct);
        await red.ChatAsync("/pvp Zb" + tag, ct);
        await blue.WaitForAsync<Pvp>(p => p.Mode == 1, HeadlessClient.DefaultTimeout, ct);
        await blue.ChatAsync("/pvp Zr" + tag, ct);
        await red.WaitForAsync<Pvp>(p => p.Mode == 2, HeadlessClient.DefaultTimeout, ct);
        return (server, red, blue, (PlayerEntity)server.Player("Zr" + tag), (PlayerEntity)server.Player("Zb" + tag));
    }

    private static Task PlaceAsync(TestServer server, PlayerEntity player, int x) =>
        server.OnTheTickAsync(() =>
        {
            player.PositionX = x;
            player.PositionY = TestServer.StartY;
        });

    [Fact]
    public async Task Duel_OutsideTheZone_Hits_ButNotWhenTheVictimIsInsideAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, red, blue, attacker, victim) = await DuelAsync("1", ct);
        await using var _ = server;
        await using var __ = red;
        await using var ___ = blue;
        await PlaceAsync(server, attacker, TestServer.StartX);
        await PlaceAsync(server, victim, TestServer.StartX + 50);
        (await red.AttackAsync(victim.Vid, ct)).Damage.Should().BePositive("both are outside the zone");

        await PlaceAsync(server, victim, ZoneStartX + 50);
        var health = victim.Health;
        for (var i = 0; i < 3; i++)
        {
            await red.SendAsync(new Attack { Vid = victim.Vid }, ct);
            await red.SyncAsync(ct);
        }

        victim.Health.Should().Be(health, "the victim is in the zone");
        red.PacketLog.Select(p => p.Packet).OfType<ChatOutcoming>().Count(m => m.Message == Notice)
            .Should().Be(1, "told once, not on every hit");
    }

    [Fact]
    public async Task Duel_WhenTheAttackerIsInsideTheZone_NoHitLandsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, red, blue, attacker, victim) = await DuelAsync("2", ct);
        await using var _ = server;
        await using var __ = red;
        await using var ___ = blue;
        await PlaceAsync(server, attacker, ZoneStartX + 50);
        await PlaceAsync(server, victim, TestServer.StartX + 50);
        var health = victim.Health;

        await red.SendAsync(new Attack { Vid = victim.Vid }, ct);
        await red.SyncAsync(ct);

        victim.Health.Should().Be(health);
        await red.WaitForAsync<ChatOutcoming>(m => m.Message == Notice, HeadlessClient.DefaultTimeout, ct);
    }
    [Fact]
    public async Task Skill_InADuel_HitsOutsideTheZone_ButNotIntoItAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (server, red, blue, attacker, victim) = await DuelAsync("3", ct, EPlayerClassGendered.WARRIOR_MALE);
        await using var _ = server;
        await using var __ = red;
        await using var ___ = blue;
        await server.OnTheTickAsync(() =>
        {
            attacker.SetPoint(EPoint.LEVEL, 30);
            attacker.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);
            attacker.Skills.SetLevel(ESkill.THREE_WAY_CUT, ESkillLevel.NORMAL17);
        });
        await PlaceAsync(server, attacker, TestServer.StartX);
        await PlaceAsync(server, victim, TestServer.StartX + 50);
        var health = victim.Health;

        await red.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.THREE_WAY_CUT, TargetVid = (int)victim.Vid }, ct);
        await red.SendAsync(new Attack { Vid = victim.Vid, SkillMotion = ESkill.THREE_WAY_CUT }, ct);
        await red.SyncAsync(ct);
        victim.Health.Should().BeLessThan(health, "both are outside the zone");

        // the skill again, the victim now in the zone: nothing lands, whatever the cast allows
        await PlaceAsync(server, victim, ZoneStartX + 50);
        health = victim.Health;
        await red.SendAsync(new Attack { Vid = victim.Vid, SkillMotion = ESkill.THREE_WAY_CUT }, ct);
        await red.SyncAsync(ct);
        victim.Health.Should().Be(health, "the victim is in the zone");
    }
}
