using System.Diagnostics;
using AwesomeAssertions;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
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
        var (bot, _) = await server.EnterGameAsync("veloz", "Veloz", ct);
        await using var __ = bot;
        var player = (PlayerEntity)server.Player("Veloz");
        var (startX, startY) = (player.PositionX, player.PositionY);
        var stopwatch = Stopwatch.StartNew();

        // Short jumps of 180 units, alternating WAIT and MOVE, sent back to back in rounds of 30 until the server
        // puts the character back. Paced by a delay, a loaded machine stretched the delays until the jumps were
        // within the speed and none was refused (the server was right): without one, a round would have to take
        // the server over 4 s to fit the speed. 300 jumps is about 70 s of running.
        var jumps = 0;
        do
        {
            for (var k = 0; k < 30; k++)
            {
                jumps++;
                await bot.SendAsync(Jumped(jumps, startX + jumps * Jump, startY), ct);
            }

            await BarrierAsync(bot, $"barreira{jumps}", ct);
        } while (!Received(bot).OfType<RemoveCharacter>().Any(r => r.Vid == player.Vid) && jumps < 300);

        var elapsedMs = stopwatch.Elapsed.TotalMilliseconds;

        // put back: the client is shown its character again where the server keeps it
        Received(bot).OfType<RemoveCharacter>().Should().Contain(r => r.Vid == player.Vid);
        server.Logs.Should().Contain(l => l.Contains("Movement of Veloz") && l.Contains("refused (TooFast"));
        // no further than the speed allows in the elapsed time (no animation data: the fallback speed)
        var speed = Entity.RunSpeedPerMs(PlayerEntity.FALLBACK_RUN_ANIMATION_SPEED, player.MovementSpeed);
        var allowed = speed * (MovementValidator.BurstMs + elapsedMs * MovementValidator.RateMargin) +
                      MovementValidator.Slack;
        (player.PositionX - startX).Should().BeLessThanOrEqualTo((int)allowed).And.BeLessThan(jumps * Jump);
        player.PositionY.Should().Be(startY);

        // kept up: the corrections come too often and the server closes the connection
        for (var i = jumps + 1; i <= jumps + 20_000 / JumpIntervalMs; i++)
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
