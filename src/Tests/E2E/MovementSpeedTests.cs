using AwesomeAssertions;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// The movement speed as the original's ComputePoints: 100, and a bonus adds its points (boots with +50 run at 150,
/// what the client is sent and moves at). Running at that speed for longer than the movement check's burst, the
/// speed-hack check (S1-05, S2-04) refuses nothing; a check still at 100 would (1.5 times, past its 1.25 margin).
/// </summary>
public sealed class MovementSpeedTests(TestServer server) : IClassFixture<TestServer>
{
    private const int StepMs = 300; // the client reports its position about this often while running
    private const int Steps = 60;

    [Fact]
    public async Task BootsWithMovementSpeed_RunAtTheOriginalsSpeed_AndAreNotTakenForASpeedHackAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, _) = await server.EnterGameAsync("botas", "Botas", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Botas");
        player.MovementSpeed.Should().Be(100, "the original's base");

        await server.GiveItemAsync(player, TestServer.Boots,
            b => b.Attributes[0] = new ItemAttribute((byte)EApplyType.MOV_SPEED, 50));
        var boots = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Boots, HeadlessClient.DefaultTimeout, ct);
        await bot.SendAsync(new ItemUse { Window = boots.Window, Position = boots.Position }, ct);

        var update = await bot.WaitForAsync<CharacterUpdate>(u => u.Vid == player.Vid && u.MoveSpeed != 100,
            HeadlessClient.DefaultTimeout, ct);
        update.MoveSpeed.Should().Be(150, "100 + 50, as the original sends it");
        player.GetPoint(EPoint.MOVE_SPEED).Should().Be(150);

        // 18 s of running at the speed the client was sent (no animation data here: the server's fallback): long
        // enough that the check's burst (3 s) cannot cover a check at 100 (1.5 × 18 s > 3 s + 1.25 × 18 s)
        var perStep = Entity.RunSpeedPerMs(PlayerEntity.FALLBACK_RUN_ANIMATION_SPEED, update.MoveSpeed) * StepMs;
        var (x, y) = (player.PositionX, player.PositionY);
        for (var i = 1; i <= Steps; i++)
        {
            await Task.Delay(StepMs, ct);
            await bot.SendAsync(new CharacterMove
            {
                MovementType = i % 2 == 0 ? CharacterMovementType.MOVE : CharacterMovementType.WAIT,
                PositionX = x + (int)(i * perStep), PositionY = y, Time = (uint)Environment.TickCount,
            }, ct);
        }

        var last = x + (int)(Steps * perStep);
        await TestServer.WaitUntilAsync(() => Task.FromResult(player.PositionX == last), "the server ran Botas", ct);
        server.Logs.Should().NotContain(l => l.Contains("Movement of Botas") && l.Contains("refused"));
    }
}
