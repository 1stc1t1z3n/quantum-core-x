using AwesomeAssertions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Skills;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.World;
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

    // Two selection packets one after the other on one connection: the second arrives in LOADING and is dropped, so
    // the number goes up once and the session that enters the world is the one that saves
    [Fact]
    public async Task TwoSelectionsInARow_OnOneConnection_TakeOneNumber_AndTheSessionSavesAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        await server.CreateAccountAsync("dupla");
        var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "dupla", TestServer.Password,
            cancellationToken: ct);
        await using (bot)
        {
            var character = await bot.CreateOrSelectCharacterAsync("Dupla", EPlayerClassGendered.SURA_MALE, ct);
            await bot.SendAsync(new SelectCharacter { Slot = 0 }, ct);
            await bot.SendAsync(new SelectCharacter { Slot = 0 }, ct);
            await bot.EnterGameAsync(ct);
            await bot.WaitForAsync<SkillLevels>(null, HeadlessClient.DefaultTimeout, ct);

            var initial = server.Player("Dupla").Player.Gold;
            await server.OnTheTickAsync(() => server.Player("Dupla").Player.Gold += Earned);
            var connection = (Connection)server.Player("Dupla").Connection;
            await bot.DisposeAsync();
            await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
            await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();

            using var scope = server.Services.CreateScope();
            var number = await scope.ServiceProvider.GetRequiredService<GameDbContext>().Players.AsNoTracking()
                .Where(x => x.Id == character.Id).Select(x => x.SessionNumber).SingleAsync(ct);
            number.Should().Be(1, "the second packet was dropped by the phase, no second number was taken");
            (await GoldAsync(server, character.Id)).Should().Be(initial + Earned);
        }
    }

    // The connection is closed (a login of the account closed it) while its selection waits for the character: the
    // selection takes no number and creates no entity
    [Fact]
    public async Task ASelectionOfAClosedConnection_TakesNoNumberAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var armed = 0;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new TestServer
        {
            ReplaceServices = services => CloseSaveTests.Decorate<IPlayerManager>(services, method =>
            {
                if (method != nameof(IPlayerManager.GetPlayerAsync) || Volatile.Read(ref armed) == 0)
                {
                    return Task.CompletedTask;
                }

                waiting.TrySetResult();
#pragma warning disable VSTHRD003 // the test completes it below
                return release.Task;
#pragma warning restore VSTHRD003
            }),
        };
        await server.InitializeAsync();
        var (first, character) = await server.EnterGameAsync("fechada", "Fechada", ct);
        var firstConnection = (Connection)server.Player("Fechada").Connection;
        await first.DisposeAsync();
        await firstConnection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);

        var accountId = (await SavedAsync(server, character.Id)).AccountId; // before the call is held
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "fechada",
            TestServer.Password, cancellationToken: ct);
        Volatile.Write(ref armed, 1);
        await bot.SendAsync(new SelectCharacter { Slot = 0 }, ct);
        await waiting.Task.WaitAsync(TestServer.ConditionTimeout, ct);
        var connection = ConnectionOf(server, accountId);
        connection.Close();
        release.SetResult();
        await connection.ExecuteTask!.WaitAsync(TestServer.ConditionTimeout, ct); // the handler ran to its end

        connection.Player.Should().BeNull();
        using var scope = server.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<GameDbContext>().Players.AsNoTracking()
            .Where(x => x.Id == character.Id).Select(x => x.SessionNumber).SingleAsync(ct))
            .Should().Be(1, "only the selection that created the character took a number");
    }

    /// <summary>Puts a player of that name in the world, so the entry of the character with it is refused (S1-64)</summary>
    internal static void HoldTheName(TestServer server, string name)
    {
        var standIn = System.Reflection.DispatchProxy.Create<IPlayerEntity, NamedPlayer>();
        var players = (Dictionary<string, IPlayerEntity>)typeof(QuantumCore.Game.World.World)
            .GetField("_players", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(server.World)!;
        lock (players) players[name] = standIn;
    }

    /// <summary>A player of the world that is only its name and an id no character has</summary>
    public class NamedPlayer : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                "get_Name" => "Recusa",
                "get_Player" => new PlayerData { Id = 0, Name = "Recusa" },
                _ => null,
            };
    }

    internal static Task WaitUntilFreedAsync(TestServer server, uint playerId, CancellationToken ct) =>
        TestServer.WaitUntilAsync(() => Task.FromResult(!server.Services.GetRequiredService<WriteBehindQueue>()
            .IsInPlay(playerId)), "the entity of the selection is freed", ct);

    /// <summary>LOADING reaches the client before the entity exists: only then does the character have a session</summary>
    internal static Task WaitUntilCreatedAsync(TestServer server, uint playerId, CancellationToken ct) =>
        TestServer.WaitUntilAsync(() => Task.FromResult(server.Services.GetRequiredService<WriteBehindQueue>()
            .IsInPlay(playerId)), "the entity of the selection is created", ct);

    // The connection closes while the selection waits for its session number: the close found no player to free, so
    // the selection frees the entity it creates after it
    [Fact]
    public async Task ASelectionThatIsClosedWhileItTakesItsNumber_FreesItsEntityAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var armed = 0;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new TestServer
        {
            ReplaceServices = services => CloseSaveTests.Decorate<IPlayerManager>(services, method =>
            {
                if (method != nameof(IPlayerManager.BeginSessionAsync) || Volatile.Read(ref armed) == 0)
                {
                    return Task.CompletedTask;
                }

                waiting.TrySetResult();
#pragma warning disable VSTHRD003 // the test completes it below
                return release.Task;
#pragma warning restore VSTHRD003
            }),
        };
        await server.InitializeAsync();
        var (first, character) = await server.EnterGameAsync("fechada2", "Fechada2", ct);
        var firstConnection = (Connection)server.Player("Fechada2").Connection;
        await first.DisposeAsync();
        await firstConnection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        var accountId = (await SavedAsync(server, character.Id)).AccountId;
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "fechada2",
            TestServer.Password, cancellationToken: ct);
        Volatile.Write(ref armed, 1);
        await bot.SendAsync(new SelectCharacter { Slot = 0 }, ct);
        await waiting.Task.WaitAsync(TestServer.ConditionTimeout, ct);
        var connection = ConnectionOf(server, accountId);
        connection.Close();
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct); // its close ran with no player
        release.SetResult();
        await connection.ExecuteTask!.WaitAsync(TestServer.ConditionTimeout, ct);

        await WaitUntilFreedAsync(server, character.Id, ct);
    }

    // The entity cannot load (its guild is read last): nothing of it stays registered
    [Fact]
    public async Task AnEntityThatFailsToLoad_IsFreedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var armed = 0;
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new TestServer
        {
            ReplaceServices = services => CloseSaveTests.Decorate<IGuildManager>(services, method =>
            {
                if (method != nameof(IGuildManager.GetGuildForPlayerAsync) || Volatile.Read(ref armed) == 0)
                {
                    return Task.CompletedTask;
                }

                loading.TrySetResult();
                return Task.FromException(new IOException("the database is down"));
            }),
        };
        await server.InitializeAsync();
        await server.CreateAccountAsync("falha");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "falha",
            TestServer.Password, cancellationToken: ct);
        Volatile.Write(ref armed, 1);

        var character = await bot.CreateOrSelectCharacterAsync("Falha", EPlayerClassGendered.SURA_MALE, ct); // LOADING
        await loading.Task.WaitAsync(TestServer.ConditionTimeout, ct); // the load is at its last step, and fails
        await TestServer.WaitUntilAsync(() => Task.FromResult(
            server.Logs.Any(x => x.Contains("Handler SelectGameCharacterHandler failed"))), "the selection failed", ct);
        await WaitUntilFreedAsync(server, character.Id, ct);
    }

    // The world refuses a second entity of the name (S1-64): the connection closes and its entity is freed
    [Fact]
    public async Task ARefusedEntry_FreesItsEntityAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        await server.CreateAccountAsync("recusa");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "recusa",
            TestServer.Password, cancellationToken: ct);
        var character = await bot.CreateOrSelectCharacterAsync("Recusa", EPlayerClassGendered.SURA_MALE, ct);
        await WaitUntilCreatedAsync(server, character.Id, ct);
        HoldTheName(server, "Recusa");

        await bot.SendAsync(new EnterGame(), ct);

        await WaitUntilFreedAsync(server, character.Id, ct);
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
