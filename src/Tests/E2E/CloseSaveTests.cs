using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.Game;
using Xunit;

namespace E2E;

/// <summary>Every way a game connection ends saves the player once</summary>
public sealed class CloseSaveTests
{
    private const int X = TestServer.StartX + 1300, Y = TestServer.StartY - 900;

    [Fact]
    public async Task ServerShutdown_WithAPlayerInGame_SavesItAsync()
    {
        // The read loop's Close ran OnCloseAsync without anybody waiting for it, so the host went on stopping (the
        // write-behind queue, the services) under the logout save
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("desligar", "Desligar", ct);
        await using var _ = bot;
        await MoveAsync(server, bot, "Desligar", ct);

        await server.StopHostAsync();

        (await SavedPositionAsync(server, character.Id)).Should().Be((X, Y));
    }

    [Fact]
    public async Task HandlerClose_WithAPlayerInGame_SavesItAndTakesItOutAsync()
    {
        // the Close() of a handler (anti-cheat, bad phase) only took the player out of the world; the save came from
        // the second Close of the read loop
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("expulso", "Expulso", ct);
        await using var _ = bot;
        await MoveAsync(server, bot, "Expulso", ct);

        server.Player("Expulso").Connection.Close();

        await TestServer.WaitUntilAsync(async () => server.World.GetPlayer("Expulso") is null &&
                                                    await SavedPositionAsync(server, character.Id) == (X, Y),
            "Expulso was taken out of the world and saved", ct);
    }

    private static async Task MoveAsync(TestServer server, QuantumCore.HeadlessClient.HeadlessClient bot,
        string name, CancellationToken ct)
    {
        var player = server.Player(name);
        await bot.MoveToAsync(X, Y, ct);
        await TestServer.WaitUntilAsync(() => Task.FromResult(player.PositionX == X && player.PositionY == Y),
            $"the server moved {name}", ct);
    }

    private static async Task<(int, int)?> SavedPositionAsync(TestServer server, uint id)
    {
        using var scope = server.Services.CreateScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IPlayerManager>().GetPlayerAsync(id);
        return saved is null ? null : (saved.PositionX, saved.PositionY);
    }
}
