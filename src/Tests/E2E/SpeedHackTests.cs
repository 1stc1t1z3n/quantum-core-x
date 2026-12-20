using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// S1-05, SEC-27 of docs/qa/matriz-seguranca-e2e.md: a speed hack with short jumps is put back and, kept up,
/// disconnected. Normal movement is the scenario of S1-04.
/// </summary>
public sealed class SpeedHackTests(TestServer server) : IClassFixture<TestServer>
{
    private const int Jump = 180;
    private const int JumpIntervalMs = 35;

    [Fact]
    public async Task Sec27_ShortJumps_ArePutBackThenDisconnectedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, character) = await server.EnterNewCharacterAsync("veloz", "Veloz", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Services.GetRequiredService<IWorld>().GetPlayers()
            .Single(p => p.Player.Id == character.Id);
        var (startX, startY) = (player.PositionX, player.PositionY);
        var stopwatch = Stopwatch.StartNew();

        // 30 jumps of 180 units every ~35 ms, alternating WAIT and MOVE: about 5000 units/s
        for (var i = 1; i <= 30; i++)
        {
            await bot.SendAsync(Jumped(i, startX + i * Jump, startY), ct);
            await Task.Delay(JumpIntervalMs, ct);
        }

        await BarrierAsync(bot, "barreira", ct);
        var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;

        // put back: the client is shown its character again where the server keeps it
        Received(bot).OfType<RemoveCharacter>().Should().Contain(r => r.Vid == player.Vid);
        server.Logs.Should().Contain(l => l.Contains("Movement of Veloz") && l.Contains("refused (TooFast"));
        // no further than the speed allows in the elapsed time (no animation data: the fallback speed)
        var speed = Entity.RunSpeedPerMs(PlayerEntity.FALLBACK_RUN_ANIMATION_SPEED, player.MovementSpeed);
        var allowed = speed * (MovementValidator.InitialBudgetMs + elapsedMs * MovementValidator.RateMargin) +
                      MovementValidator.Slack;
        (player.PositionX - startX).Should().BeLessThanOrEqualTo((int)allowed).And.BeLessThan(30 * Jump);
        player.PositionY.Should().Be(startY);

        // kept up: the corrections come too often and the server closes the connection
        for (var i = 31; i < 31 + 20_000 / JumpIntervalMs; i++)
        {
            if (server.Logs.Any(l => l.Contains("Closing the connection of Veloz")))
            {
                break;
            }

            try
            {
                await bot.SendAsync(Jumped(i, startX + i * Jump, startY), ct);
            }
            catch (IOException)
            {
                break;
            }

            await Task.Delay(JumpIntervalMs, ct);
        }

        server.Logs.Should().Contain(l => l.Contains("Closing the connection of Veloz"));
        var wait = () => bot.WaitForAsync<ChatOutcoming>(_ => false, HeadlessClient.DefaultTimeout, ct);
        await wait.Should().ThrowAsync<IOException>();
    }

    private static CharacterMove Jumped(int i, int x, int y) => new()
    {
        MovementType = i % 2 == 0 ? CharacterMovementType.MOVE : CharacterMovementType.WAIT,
        PositionX = x,
        PositionY = y,
        Time = (uint)Environment.TickCount
    };

    /// <summary>Unknown command: the server answers on the same connection after the packets sent before it</summary>
    private static async Task BarrierAsync(HeadlessClient bot, string name, CancellationToken ct)
    {
        await bot.SendAsync(new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "/" + name }, ct);
        await bot.WaitForAsync<ChatOutcoming>(m => m.Message.Contains(name), HeadlessClient.DefaultTimeout, ct);
    }

    private static IEnumerable<object> Received(HeadlessClient bot) =>
        bot.PacketLog.Where(e => !e.Sent && e.Connection == "game").Select(e => e.Packet);
}
