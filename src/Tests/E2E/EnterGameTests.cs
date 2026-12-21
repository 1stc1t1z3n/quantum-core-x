using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.Core.Event;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.World.Entities;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>What the entry into the world starts, and only when the entry is accepted</summary>
public sealed class EnterGameTests
{
    /// <summary>The entity the connection of that character holds once the selection loaded it</summary>
    private static async Task<PlayerEntity> EntityOfAsync(TestServer server, uint id, CancellationToken ct)
    {
        PlayerEntity? entity = null;
        await TestServer.WaitUntilAsync(() =>
        {
            entity = server.Services.GetRequiredService<IGameServer>().Connections.OfType<GameConnection>()
                .Select(c => c.Player).OfType<PlayerEntity>().SingleOrDefault(p => p.Player.Id == id);
            return Task.FromResult(entity is not null);
        }, "the entity of the selection exists", ct);
        return entity!;
    }

    [Fact]
    public async Task AnAcceptedEntry_StartsThePlayTimeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("tempo", "Tempo", ct);
        await using var _ = bot;

        ((PlayerEntity)server.Player("Tempo")).PlayTimeCountedTo.Should().NotBeNull();
    }

    [Fact]
    public async Task ARefusedEntry_DoesNotTouchThePlayTimeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        await server.CreateAccountAsync("tempo2");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "tempo2",
            TestServer.Password, cancellationToken: ct);
        var character = await bot.CreateOrSelectCharacterAsync("Recusa", EPlayerClassGendered.SURA_MALE, ct);
        await SingleSessionTests.WaitUntilCreatedAsync(server, character.Id, ct);
        var entity = await EntityOfAsync(server, character.Id, ct);
        SingleSessionTests.HoldTheName(server, "Recusa");

        await bot.SendAsync(new EnterGame(), ct);

        await SingleSessionTests.WaitUntilFreedAsync(server, character.Id, ct);
        entity.PlayTimeCountedTo.Should().BeNull("a refused entry starts no session");
    }
}