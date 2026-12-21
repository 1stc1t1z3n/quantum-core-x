using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.QuickBar;
using QuantumCore.Core.Networking;
using QuantumCore.Game;
using QuantumCore.Game.Packets.General;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.World.Entities;
using QuantumCore.HeadlessClient;
using Xunit;

namespace E2E;

/// <summary>
/// A warp leaves the world as every other way out: the client gets the Warp, and the key to reconnect with, only
/// once everything of the player is in the database, where the destination reads it
/// </summary>
public sealed class WarpSaveTests
{
    private const int X = TestServer.StartX + 3000, Y = TestServer.StartY + 2000;

    /// <summary>Holds (or fails) one step of the logout save: by default the character row, the last one</summary>
    private sealed class SaveGate
    {
        private readonly TaskCompletionSource _saving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _saves;

        public int Saves => Volatile.Read(ref _saves);

        public void Release() => _release.TrySetResult();
        public void Fail() => _release.TrySetException(new IOException("the database is down"));
        public Task SavingAsync(CancellationToken ct) => _saving.Task.WaitAsync(TestServer.ConditionTimeout, ct);

        public Task<TestServer> StartServerAsync() =>
            StartServerAsync<IPlayerManager>(nameof(IPlayerManager.SetPlayerAsync));

        public async Task<TestServer> StartServerAsync<T>(string step) where T : class
        {
            var server = new TestServer
            {
                ReplaceServices = services => Hold<T>(services, step)
            };
            await server.InitializeAsync();
            return server;
        }

        public void Hold<T>(IServiceCollection services, string step) where T : class =>
            CloseSaveTests.Decorate<T>(services, method =>
            {
                if (method != step) return Task.CompletedTask;
                Interlocked.Increment(ref _saves);
                _saving.TrySetResult();
#pragma warning disable VSTHRD003 // the test completes it
                return _release.Task;
#pragma warning restore VSTHRD003
            });
    }

    [Fact]
    public async Task Warp_WhenTheClientGetsIt_EverythingIsInTheDatabaseAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new SaveGate();
        await using var server = await gate.StartServerAsync();
        var (bot, character) = await server.EnterGameAsync("viagem", "Viagem", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("Viagem");
        var connection = (GameConnection)player.Connection;
        await server.GiveItemAsync(player, TestServer.Sword);

        await server.OnTheTickAsync(() =>
        {
            player.Skills[ESkill.LEADERSHIP]!.Level = ESkillLevel.NORMAL17;
            player.QuickSlotBar.Add(3, new QuickSlotData { Type = 1, Position = 7 });
            player.SetPoint(EPoint.GOLD, 4321);
            // walking when it warps: the walk goes on while the save runs and is not what is saved
            player.Goto(TestServer.StartX + 600, TestServer.StartY, player.Connection.Server.Clock.Now);
            player.Teleport(X, Y);
        });
        await gate.SavingAsync(ct);
        await server.OnTheTickAsync(() => player.Teleport(X + 700, Y)); // the warp that began goes on

        // a Warp already on its way does not wait for the save: what it finds in the database is checked below
        if (!connection.WarpPending) gate.Release();
        var warp = await bot.WaitForAsync<Warp>(null, TestServer.ConditionTimeout, ct);
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var row = await db.Players.AsNoTracking().Include(x => x.QuickSlots).SingleAsync(x => x.Id == character.Id, ct);
        var skill = await db.PlayerSkills.AsNoTracking().SingleOrDefaultAsync(
            x => x.PlayerId == character.Id && x.SkillId == (uint)ESkill.LEADERSHIP, ct);
        var items = await db.Items.AsNoTracking().Where(x => x.PlayerId == character.Id).ToListAsync(ct);
        gate.Release();

        skill.Should().NotBeNull("the skills are saved before the Warp");
        skill!.Level.Should().Be((byte)ESkillLevel.NORMAL17);
        row.QuickSlots.Should().ContainSingle(x => x.Slot == 3 && x.Value == 7);
        row.Gold.Should().Be(4321);
        items.Should().ContainSingle(x => x.ItemId == TestServer.Sword);
        (row.PositionX, row.PositionY).Should().Be((X, Y));
        (warp.PositionX, warp.PositionY).Should().Be((X, Y));
        connection.WarpPending.Should().BeTrue();
    }

    [Fact]
    public async Task Warp_WhoseSaveFails_EndsTheSessionWithoutAWarpAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new SaveGate();
        await using var server = await gate.StartServerAsync();
        var (bot, _) = await server.EnterGameAsync("semviagem", "SemViagem", ct);
        await using var __ = bot;
        var player = server.Player("SemViagem");
        var connection = (GameConnection)player.Connection;

        gate.Fail();
        player.Teleport(X, Y);
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);

        bot.PacketLog.Should().NotContain(x => x.Packet is Warp);
        await ShouldBeFreeAsync(server, connection);
        server.World.GetPlayer("SemViagem").Should().BeNull();
    }

    [Fact]
    public async Task Warp_WhoseConnectionClosesDuringTheSave_FreesTheAccountAndKeepsTheDestinationAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new SaveGate();
        await using var server = await gate.StartServerAsync();
        var (bot, character) = await server.EnterGameAsync("caida", "Caida", ct);
        await using var _ = bot;
        var player = server.Player("Caida");
        var connection = (GameConnection)player.Connection;

        player.Teleport(X, Y);
        await gate.SavingAsync(ct);
        connection.Close();
        gate.Release();
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);

        await ShouldBeFreeAsync(server, connection);
        gate.Saves.Should().Be(1);
        (await SavedPositionAsync(server, character.Id)).Should().Be((X, Y));
    }

    [Theory]
    [InlineData("quit")]
    [InlineData("logout")]
    [InlineData("phase_select")]
    [InlineData("warp")]
    [InlineData("close")]
    public async Task SlowSaveOnTheWayOut_KeepsTheAccountKeyAsync(string way)
    {
        var ct = TestContext.Current.CancellationToken;
        var gate = new SaveGate();
        await using var server = await gate.StartServerAsync();
        var (bot, _) = await server.EnterGameAsync("demora", "Demora", ct);
        await using var __ = bot;
        bot.AnswerPings = false; // the read loop waits for the command: no pong renews the key
        var player = server.Player("Demora");
        var connection = (GameConnection)player.Connection;
        var shared = server.Services.GetRequiredService<ICacheManager>().Shared;
        var key = $"account:token:{connection.AccountId}";
        var ttl = TimeSpan.FromSeconds(3);

        await shared.ExpireAsync(key, ttl);
        if (way == "warp") player.Teleport(X, Y);
        else if (way == "close") connection.Close();
        else await bot.ChatAsync("/" + way, ct);
        await gate.SavingAsync(ct);
        await shared.SetAsync("probe", 1, ttl); // expires after the last expiry the key had before the way out
        await TestServer.WaitUntilAsync(async () => await shared.ExistsAsync("probe") == 0, "the old expiry passed", ct);
        var held = await shared.ExistsAsync(key);
        gate.Release();

        held.Should().Be(1, "auth answers ALREADY while the save runs");
        if (way == "warp")
        {
            await bot.WaitForAsync<Warp>(null, TestServer.ConditionTimeout, ct); // the session goes on elsewhere
            return;
        }

        if (way == "phase_select")
        {
            await bot.WaitForAsync<Characters>(null, TestServer.ConditionTimeout, ct); // the session goes on
            return;
        }

        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await ShouldBeFreeAsync(server, connection);
    }

    [Fact]
    public async Task Warp_OfAPlayerNeverPlacedInTheWorld_SavesTheDestinationAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        await server.CreateAccountAsync("fora");
        await using var bot = await HeadlessClient.ConnectAsync(server.Auth, server.Game, "fora", TestServer.Password,
            cancellationToken: ct);
        await bot.CreateOrSelectCharacterAsync("Fora", EPlayerClassGendered.SURA_MALE, ct);
        var connection = (GameConnection)server.Services.GetRequiredService<IGameServer>().Connections.Single();
        // the client gets the LOADING phase before the server has loaded the player
        await TestServer.WaitUntilAsync(() => Task.FromResult(connection.Player is not null), "the player was loaded", ct);
        var player = connection.Player!;

        player.Teleport(X, Y);
        await bot.WaitForAsync<Warp>(null, TestServer.ConditionTimeout, ct);

        server.World.GetPlayer("Fora").Should().BeNull();
        (await SavedPositionAsync(server, player.Player.Id)).Should().Be((X, Y));
    }

    [Fact]
    public async Task Warp_WhileAHandlerOfThePlayerRuns_WaitsForItAndDropsTheNextPacketsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        SaveGate drop = new(), save = new();
        await using var server = new TestServer
        {
            ReplaceServices = services =>
            {
                drop.Hold<IItemRepository>(services, nameof(IItemRepository.DeleteItemAsync));
                save.Hold<IPlayerManager>(services, nameof(IPlayerManager.SetPlayerAsync));
            }
        };
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("ameio", "AMeio", ct);
        await using var _ = bot;
        bot.AnswerPings = false; // the pongs below are the test's
        var player = server.Player("AMeio");
        await server.GiveItemAsync(player, TestServer.Sword);
        var slot = await bot.WaitForAsync<SetItem>(i => i.ItemId == TestServer.Sword, TestServer.ConditionTimeout, ct);

        await bot.SendAsync(new ItemDrop { Window = slot.Window, Position = slot.Position, Count = slot.Count }, ct);
        await drop.SavingAsync(ct);
        await server.OnTheTickAsync(() => player.Teleport(X, Y));
        // the ticks a warp that does not wait needs to leave the world, and more
        for (var i = 0; i < 20; i++) await server.OnTheTickAsync(() => { });
        var waited = server.World.GetPlayer("AMeio") is not null && save.Saves == 0;

        await bot.SendAsync(new QuickBarAdd { Position = 3, Slot = new QuickSlot { Type = 1, Position = 7 } }, ct);
        // the server answers each pong: two answers more (one may be its own ping) and it read the packet before them
        var pings = Pings();
        await bot.SendAsync(new Pong(), ct);
        await bot.SendAsync(new Pong(), ct);
        drop.Release();
        await TestServer.WaitUntilAsync(() => Task.FromResult(Pings() >= pings + 2), "the server read the packets", ct);
        var slotSet = player.QuickSlotBar.Slots[3];
        save.Release();
        await bot.WaitForAsync<Warp>(null, TestServer.ConditionTimeout, ct);

        waited.Should().BeTrue("the drop that began ends before the player leaves");
        slotSet.Should().BeNull("a packet after the warp began changes nothing");
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        (await db.Items.AsNoTracking().AnyAsync(x => x.PlayerId == character.Id, ct)).Should()
            .BeFalse("the drop was saved");
        (await db.Players.AsNoTracking().Where(x => x.Id == character.Id).SelectMany(x => x.QuickSlots).AnyAsync(ct))
            .Should().BeFalse();

        int Pings() => bot.PacketLog.Count(x => !x.Sent && x.Packet is Ping);
    }

    // No core has a map at the destination: there is nowhere to send the player, so it stays where it is, in the
    // world, and what is saved is the position it has
    [Fact]
    public async Task AWarpToAPlaceWithoutAMap_IsRefused_ThePlayerStaysAndTheSavedPositionIsKeptAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = new TestServer();
        await server.InitializeAsync();
        var (bot, character) = await server.EnterGameAsync("semdestino", "SemDestino", ct);
        await using var _ = bot;
        var player = (PlayerEntity)server.Player("SemDestino");
        var connection = (Connection)player.Connection;
        var (startX, startY) = (player.PositionX, player.PositionY);

        await server.OnTheTickAsync(() => player.Teleport(TestServer.StartX + 5_000_000, TestServer.StartY));
        for (var i = 0; i < 20; i++) await server.OnTheTickAsync(() => { }); // the ticks a warp needs to leave

        server.World.GetPlayer("SemDestino").Should().BeSameAs(player, "the player is still in the world");
        player.WarpTo.Should().BeNull();
        bot.PacketLog.Should().NotContain(x => !x.Sent && x.Packet is Warp);
        // S1-144: and the player is told, instead of a warp that just does nothing
        await bot.WaitForAsync<ChatOutcoming>(m => m.MessageType == ChatMessageType.INFO && m.Message.Contains("viajar"),
            HeadlessClient.DefaultTimeout, ct);

        await bot.DisposeAsync();
        await connection.Closing.WaitAsync(TestServer.ConditionTimeout, ct);
        await server.Services.GetRequiredService<WriteBehindQueue>().FlushAsync();
        (await SavedPositionAsync(server, character.Id)).Should().Be((startX, startY));
    }

    private static async Task<(int, int)> SavedPositionAsync(TestServer server, uint id)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var saved = await scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>().GetPlayerAsync(id);
        return (saved!.PositionX, saved.PositionY);
    }

    private static async Task ShouldBeFreeAsync(TestServer server, GameConnection connection)
    {
        var cache = server.Services.GetRequiredService<ICacheManager>();
        (await cache.Shared.ExistsAsync($"account:token:{connection.AccountId}")).Should().Be(0, "the account is free");
        (await cache.Server.ExistsAsync($"token:{connection.SessionKey}")).Should().Be(0, "no key without a Warp");
    }
}
