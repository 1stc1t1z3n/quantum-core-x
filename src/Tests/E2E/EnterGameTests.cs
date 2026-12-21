using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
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

    /// <summary>In the quad tree beside the start: while <see cref="Broken"/>, who enters there reads it and fails</summary>
    public class Neighbour : System.Reflection.DispatchProxy
    {
        private volatile bool _broken;

        public bool Broken { get => _broken; set => _broken = value; }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(method);
            return method.Name switch
            {
                "get_PositionX" => Broken ? throw new InvalidOperationException("broken neighbour") : TestServer.StartX,
                "get_PositionY" => TestServer.StartY,
                "get_Type" => EEntityType.MONSTER,
                _ => method.ReturnType is { IsValueType: true } type && type != typeof(void)
                    ? Activator.CreateInstance(type) : null
            };
        }
    }

    [Fact]
    public async Task AnEntryThatFailsOnTheMap_SavesOnce_FreesThePlayer_AndTheNextLoginIsAtTheSamePlaceAsync()
    {
        const int x = TestServer.StartX + 600, y = TestServer.StartY + 300;
        var ct = TestContext.Current.CancellationToken;
        var saves = 0;
        await using var server = new TestServer
        {
            ReplaceServices = services => CloseSaveTests.Decorate<IPlayerManager>(services, method =>
            {
                if (method == nameof(IPlayerManager.SetPlayerAsync)) Interlocked.Increment(ref saves);
                return Task.CompletedTask;
            })
        };
        await server.InitializeAsync();
        var (first, character) = await server.EnterGameAsync("entrada", "Entrada", ct);
        await using (first)
        {
            var player = (PlayerEntity)server.Player("Entrada");
            await server.OnTheTickAsync(() => (player.PositionX, player.PositionY) = (x, y));
        }

        await SingleSessionTests.WaitUntilFreedAsync(server, character.Id, ct);
        var neighbour = System.Reflection.DispatchProxy.Create<IEntity, Neighbour>();
        await server.OnTheTickAsync(() => server.World.SpawnEntity(neighbour));
        var map = server.World.GetMapAt(TestServer.StartX, TestServer.StartY)!;
        await TestServer.WaitUntilAsync(async () =>
        {
            var there = false;
            await server.OnTheTickAsync(() => there = map.Entities.Contains(neighbour));
            return there;
        }, "the neighbour is on the map", ct);

        await using (var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "entrada",
                         TestServer.Password, cancellationToken: ct))
        {
            await bot.CreateOrSelectCharacterAsync("Entrada", EPlayerClassGendered.SURA_MALE, ct);
            await SingleSessionTests.WaitUntilCreatedAsync(server, character.Id, ct);
            var entity = await EntityOfAsync(server, character.Id, ct);
            var connection = (GameConnection)entity.Connection;
            Volatile.Write(ref saves, 0);
            ((Neighbour)(object)neighbour).Broken = true;

            await bot.SendAsync(new EnterGame(), ct);

            await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct); // the server ends it, not the bot
            await SingleSessionTests.WaitUntilFreedAsync(server, character.Id, ct);
            ((Neighbour)(object)neighbour).Broken = false;
            server.Logs.Should().Contain(m => m.Contains("failed in entry"));
            Volatile.Read(ref saves).Should().Be(1);
            server.World.GetPlayer("Entrada").Should().BeNull();
            (entity.Map, entity.LastQuadTree).Should().Be((null, null));
            await server.OnTheTickAsync(() => map.Entities.Should().NotContain(entity));
        }

        var (again, _) = await server.EnterGameAsync("entrada", "Entrada", ct);
        await using var __ = again;
        var back = (PlayerEntity)server.Player("Entrada");
        await TestServer.WaitUntilAsync(() => Task.FromResult(back.Map is not null), "the player is on the map", ct);
        (back.PositionX, back.PositionY).Should().Be((x, y));
    }

    // The saved position is in no map of this core: the player is not placed, so nothing of the entry goes on
    [Fact]
    public async Task APositionWithoutAMap_StartsNoTimers_ClosesTheConnection_AndFreesTheEntityAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        await server.CreateAccountAsync("semmapa");
        uint id;
        await using (var first = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "semmapa",
                         TestServer.Password, cancellationToken: ct))
        {
            id = (await first.CreateOrSelectCharacterAsync("Semmapa", EPlayerClassGendered.SURA_MALE, ct)).Id;
        }

        using (var scope = server.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            await db.Players.Where(x => x.Id == id).ExecuteUpdateAsync(x => x
                .SetProperty(p => p.PositionX, 1).SetProperty(p => p.PositionY, 1), ct);
            db.PlayerAffects.Add(new PlayerAffect { PlayerId = id, Type = 1, ApplyOn = 1, Value = 5, Duration = 600 });
            await db.SaveChangesAsync(ct);
        }

        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "semmapa",
            TestServer.Password, cancellationToken: ct);
        await bot.CreateOrSelectCharacterAsync("Semmapa", EPlayerClassGendered.SURA_MALE, ct);
        await SingleSessionTests.WaitUntilCreatedAsync(server, id, ct);
        var entity = await EntityOfAsync(server, id, ct);
        var events = server.Services.GetRequiredService<EventSystem>();

        await bot.SendAsync(new EnterGame(), ct);

        await SingleSessionTests.WaitUntilFreedAsync(server, id, ct);
        events.Count.Should().Be(0, "the affects of a player that never entered the world start no timers");
        entity.PlayTimeCountedTo.Should().BeNull("the entry was not accepted: no session");
    }
}
