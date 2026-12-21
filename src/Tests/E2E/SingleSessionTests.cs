using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// One live game connection per account: a login of the account closes the others first, and what they loaded
/// before never overwrites the new session's save nor enters the world.
/// </summary>
public sealed class SingleSessionTests
{
    private const uint Earned = 500;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldSessionInLoading_DoesNotOverwriteTheNewSessionsSave_NorEntersLateAsync(bool entersLate)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();

        var (first, character) = await server.EnterGameAsync("unica", "Unica", ct);
        var initial = server.Player("Unica").Player.Gold;
        var firstConnection = (Connection)server.Player("Unica").Connection;
        await first.DisposeAsync();
        await firstConnection.Closing.WaitAsync(TestServer.ConditionTimeout, ct); // its account key is free after it

        // the old session: selected the character, not in the game yet
        await using var stale = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "unica",
            TestServer.Password, cancellationToken: ct);
        await stale.CreateOrSelectCharacterAsync("Unica", EPlayerClassGendered.SURA_MALE, ct);
        var accountId = (await SavedAsync(server, character.Id)).AccountId;
        var old = ConnectionOf(server, accountId);
        // the client gets the LOADING phase before the server has loaded the player
        await TestServer.WaitUntilAsync(() => Task.FromResult(old.Player is not null), "the player was loaded", ct);
        await server.Services.GetRequiredService<ICacheManager>().Shared.DelAsync($"account:token:{accountId}");

        // the new session earns gold and leaves
        var (second, _) = await server.EnterGameAsync("unica", "Unica", ct);
        old.Closing.IsCompleted.Should().BeTrue("the login waited for the old connection to close");
        ConnectionsOf(server, accountId).Should().NotContain(old);
        await server.OnTheTickAsync(() => server.Player("Unica").Player.Gold += Earned);
        var current = (Connection)server.Player("Unica").Connection;
        await second.DisposeAsync();
        await current.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();

        if (entersLate)
        {
            try
            {
                await stale.EnterGameAsync(ct);
            }
            catch (Exception)
            {
                // closed: nothing to enter
            }
        }

        await old.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        server.World.GetPlayer("Unica").Should().BeNull("the old session never entered the world");
        (await GoldAsync(server, character.Id)).Should().Be(initial + Earned);
    }

    [Fact]
    public async Task OldSessionInGame_SavesItsInMemoryChanges_BeforeTheNewSessionLoadsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (first, character) = await server.EnterGameAsync("emjogo", "EmJogo", ct);
        await using var _ = first;
        var initial = server.Player("EmJogo").Player.Gold;
        await server.OnTheTickAsync(() => server.Player("EmJogo").Player.Gold += Earned); // only in memory
        var accountId = (await SavedAsync(server, character.Id)).AccountId;
        var old = ConnectionOf(server, accountId);
        await server.Services.GetRequiredService<ICacheManager>().Shared.DelAsync($"account:token:{accountId}");

        var (second, _) = await server.EnterGameAsync("emjogo", "EmJogo", ct);
        await using var __ = second;

        old.Closing.IsCompleted.Should().BeTrue();
        server.Player("EmJogo").Player.Gold.Should().Be(initial + Earned, "the new session loaded the old one's save");
    }

    [Fact]
    public async Task ConnectionClosedInLoading_SavesNothing_AndIsMarkedAsLeftTheGameAsync()
    {
        // an EnterGame still waiting for the cache then does not put the player in the world
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (first, character) = await server.EnterGameAsync("carrega", "Carrega", ct);
        var firstConnection = (Connection)server.Player("Carrega").Connection;
        await first.DisposeAsync();
        await firstConnection.Closing.WaitAsync(TestServer.ConditionTimeout, ct); // its account key is free after it
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "carrega",
            TestServer.Password, cancellationToken: ct);
        await bot.CreateOrSelectCharacterAsync("Carrega", EPlayerClassGendered.SURA_MALE, ct);
        var old = ConnectionOf(server, (await SavedAsync(server, character.Id)).AccountId);
        // the client gets the LOADING phase before the server has loaded the player
        await TestServer.WaitUntilAsync(() => Task.FromResult(old.Player is not null), "the player was loaded", ct);
        var player = (PlayerEntity)old.Player!;

        var saved = (await SavedAsync(server, character.Id)).Gold;
        await server.OnTheTickAsync(() => player.Player.Gold += Earned);

        await bot.DisposeAsync();
        await old.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();

        player.LeftTheGame.Should().BeTrue();
        (await GoldAsync(server, character.Id)).Should().Be(saved, "it never entered the game: nothing to save");
    }

    private static GameConnection ConnectionOf(TestServer server, Guid accountId) =>
        ConnectionsOf(server, accountId).Single();

    private static GameConnection[] ConnectionsOf(TestServer server, Guid accountId) =>
        server.Services.GetRequiredService<IGameServer>().Connections
            .Where(c => c.AccountId == accountId).OfType<GameConnection>().ToArray();

    private static async Task<PlayerData> SavedAsync(TestServer server, uint id)
    {
        using var scope = server.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<IPlayerManager>().GetPlayerAsync(id))!;
    }

    private static async Task<uint> GoldAsync(TestServer server, uint id) => (await SavedAsync(server, id)).Gold;
}
