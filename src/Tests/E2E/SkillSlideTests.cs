using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game.Services;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>The slide of a victim thrown by a skill stops at a thin wall and before a zone without PvP</summary>
public sealed class SkillSlideTests
{
    private const int WallStart = TestServer.StartX + 130, WallEnd = TestServer.StartX + 160;
    private const int ZoneStart = TestServer.StartX + 1000;

    private sealed class Ground : IMapAttributeProvider
    {
        public Task<IMapAttributeSet?> GetAttributesAsync(string mapName, Coordinates position, uint mapWidth,
            uint mapHeight, CancellationToken cancellationToken = default) =>
            Task.FromResult<IMapAttributeSet?>(new Set());

        private sealed class Set : IMapAttributeSet
        {
            // a wall 30 units thick (thinner than what the movement check lets through) and a zone without PvP
            public EMapAttributes GetAttributesAt(Coordinates coords) =>
                coords.X >= WallStart && coords.X < WallEnd ? EMapAttributes.BLOCK
                : coords.X >= ZoneStart ? EMapAttributes.NON_PVP
                : EMapAttributes.NONE;
        }
    }

    [Fact]
    public async Task Crush_StopsBeforeAThinWall_AndTheVictimCanMoveOnFromThereAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var server = new TestServer
        {
            ReplaceServices = services =>
            {
                services.RemoveAll<IMapAttributeProvider>();
                services.AddSingleton<IMapAttributeProvider, Ground>();
            }
        };
        await server.InitializeAsync();
        await using var _ = server;
        var (red, _) = await server.EnterGameAsync("sr", "Sr", ct, EPlayerClassGendered.WARRIOR_MALE);
        await using var __ = red;
        var (blue, _) = await server.EnterGameAsync("sb", "Sb", ct);
        await using var ___ = blue;
        await red.ChatAsync("/pvp Sb", ct);
        await blue.WaitForAsync<Pvp>(p => p.Mode == 1, HeadlessClient.DefaultTimeout, ct);
        await blue.ChatAsync("/pvp Sr", ct);
        await red.WaitForAsync<Pvp>(p => p.Mode == 2, HeadlessClient.DefaultTimeout, ct);
        var attacker = (PlayerEntity)server.Player("Sr");
        var victim = (PlayerEntity)server.Player("Sb");
        await server.OnTheTickAsync(() =>
        {
            attacker.SetPoint(EPoint.LEVEL, 30);
            attacker.Skills.SetSkillGroup(ESkillGroup.BRANCH_B);
            attacker.Skills.SetLevel(ESkill.BASH, ESkillLevel.NORMAL17);
            attacker.PositionX = TestServer.StartX;
            attacker.PositionY = TestServer.StartY;
            victim.PositionX = TestServer.StartX + 100;
            victim.PositionY = TestServer.StartY;
        });

        await red.SendAsync(new PlayerUseSkill { SkillId = (int)ESkill.BASH, TargetVid = (int)victim.Vid }, ct);
        await red.SendAsync(new Attack { Vid = victim.Vid, SkillMotion = ESkill.BASH }, ct);
        await red.SyncAsync(ct);

        victim.PositionX.Should().BeGreaterThan(TestServer.StartX + 100, "thrown away from the attacker");
        victim.PositionX.Should().BeLessThan(WallStart, "and stopped by the wall, not across it");
        await blue.WaitForAsync<SyncPositionOut>(null, HeadlessClient.DefaultTimeout, ct);

        // the next move of the victim, from where it was left, is taken
        var (x, y) = (victim.PositionX - 50, victim.PositionY + 50);
        await blue.MoveToAsync(x, y, ct);
        await TestServer.WaitUntilAsync(() => Task.FromResult(victim.PositionX == x && victim.PositionY == y),
            "the move from the new place was taken", ct);
    }
}
