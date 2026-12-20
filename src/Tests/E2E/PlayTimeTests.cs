using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.Commands;
using QuantumCore.Game.Persistence;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>Every way out of the game counts the session's play time once</summary>
public sealed class PlayTimeTests(TestServer server) : IClassFixture<TestServer>
{
    private static readonly TimeSpan Session = TimeSpan.FromHours(1);

    [Theory]
    [InlineData("quit")] // counted by the command: the close after it must not count again
    [InlineData("logout")]
    [InlineData("warp")] // counted by the close only, which no longer counts a player out of the world
    [InlineData("kick")] // main did not count the hour either
    [InlineData("lost")]
    public async Task LeavingTheGame_CountsThePlayTimeOnceAsync(string way)
    {
        var ct = TestContext.Current.CancellationToken;
        var name = "Tempo" + way;
        var (bot, character) = await server.EnterGameAsync("tempo" + way, name, ct);
        await using var _ = bot;
        var player = server.Player(name);
        var connection = (Connection)player.Connection;

        // an hour in the game without waiting for it: the session started an hour before now (rounded down, the
        // uptime may be under an hour)
        var started = player.Connection.Server.Clock.Elapsed - Session;
        await server.Services.GetRequiredService<ICacheManager>().Server
            .SetAsync($"player:{character.Id}:loggedInTime", (long)Math.Floor(started.TotalMilliseconds));

        switch (way)
        {
            case "quit" or "logout":
                await bot.ChatAsync("/" + way, ct);
                break;
            case "warp":
                // the warp runs on the tick (S1-60), Teleport only posts it: the client leaves for the destination
                // once it gets the Warp. A close before that counts once as well (Game.Tests.PlayTimeCountTests).
                await Task.Run(() => player.Teleport(TestServer.StartX + 500, TestServer.StartY), ct);
                await bot.WaitForAsync<Warp>(null, HeadlessClient.DefaultTimeout, ct);
                await bot.DisposeAsync();
                break;
            case "kick":
                await new KickCommand(server.World).ExecuteAsync(
                    new CommandContext<KickCommandOptions>(player, new KickCommandOptions { Target = name }));
                break;
            case "lost":
                await bot.DisposeAsync();
                break;
        }

        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        using var scope = server.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IPlayerManager>().GetPlayerAsync(character.Id);
        TimeSpan.FromMilliseconds(saved!.PlayTime).Should()
            .BeGreaterThanOrEqualTo(Session).And.BeLessThan(Session + TimeSpan.FromMinutes(1));
    }
}
