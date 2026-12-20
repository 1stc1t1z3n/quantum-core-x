using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.Persistence;
using Xunit;

namespace E2E;

/// <summary>
/// S1-135: a warp that runs after the connection closed (posted to the tick before the close, e.g. by a quest, a GM
/// or the move out of the map) leaves nothing behind: as in the original, a character without its connection cannot
/// warp
/// </summary>
public sealed class WarpAfterCloseTests(TestServer server) : IClassFixture<TestServer>
{
    [Fact]
    public async Task WarpAfterTheClose_IssuesNoSessionKey_AndSavesNoSecondSnapshotAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var (bot, character) = await server.EnterGameAsync("warpfecho", "WarpFecho", ct);
        var player = server.Player("WarpFecho");
        var connection = (Connection)player.Connection;
        var token = $"token:{player.Connection.SessionKey}";
        var cache = server.Services.GetRequiredService<ICacheManager>().Server;
        var writeBehind = server.Services.GetRequiredService<WriteBehindQueue>();

        await bot.DisposeAsync();
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await writeBehind.FlushAsync();
        var savedAtTheClose = await SavedPositionAsync(character.Id);
        (await cache.ExistsAsync(token)).Should().Be(0, "TokenLogin consumed the key and the close issued none");

        await Task.Run(() => player.Teleport(TestServer.StartX + 500, TestServer.StartY), ct);

        // the warp ran: it either issued the key (the bug) or gave up
        await TestServer.WaitUntilAsync(async () => await cache.ExistsAsync(token) == 1 ||
                                                    server.Logs.Any(x => x.Contains("Warp of WarpFecho dropped",
                                                        StringComparison.Ordinal)),
            "the warp after the close ran", ct);
        (await cache.ExistsAsync(token)).Should().Be(0, "nobody may log in with the key of a closed session");
        await writeBehind.FlushAsync();
        (await SavedPositionAsync(character.Id)).Should().Be(savedAtTheClose,
            "the close saved the player; the warp must not save it again (with the destination)");
    }

    private async Task<(int, int)?> SavedPositionAsync(uint id)
    {
        using var scope = server.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IPlayerManager>().GetPlayerAsync(id);
        return saved is null ? null : (saved.PositionX, saved.PositionY);
    }
}
