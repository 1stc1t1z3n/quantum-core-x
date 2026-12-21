using Game.Tests.Extensions;
using System.Net;
using AwesomeAssertions;
using Core.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Extensions;
using QuantumCore.Game;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Core.Event;

namespace Game.Tests;

public class WorldTests : IAsyncLifetime
{
    private const uint REMOTE_X = 1024 * Map.MAP_UNIT; // a map of another core, which has not registered it

    private World _world = null!;
    private PlayerEntity _playerEntity = null!;
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly ServerClock _clock;
    private readonly GameServer _gameServer;
    private readonly ServiceProvider _services;
    private static readonly string[] returnThis = ["maps:test_map"];

    public WorldTests()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { { "Hosting:IpAddress", "0.0.0.0" } })
            .Build();
        _services = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(_ => config)
            .AddCoreServices(config)
            .AddGameServices()
            .AddSingleton(Substitute.For<IServerBase>())
            .AddSingleton(Substitute.For<IGameServer>())
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.ConnectionString = "Server:abc;";
                opts.Provider = DatabaseProvider.MYSQL;
            })
            .Replace(new ServiceDescriptor(typeof(IAtlasProvider), provider =>
            {
                var mock = Substitute.For<IAtlasProvider>();
                mock.GetAsync(Arg.Any<IWorld>()).Returns(info =>
                [
                    new Map(provider.GetRequiredService<IMonsterManager>(),
                        provider.GetRequiredService<IAnimationManager>(),
                        provider.GetRequiredService<ICacheManager>(), info.Arg<IWorld>()!,
                        provider.GetRequiredService<ILogger<Map>>(),
                        provider.GetRequiredService<ISpawnPointProvider>(),
                        provider.GetRequiredService<IMapAttributeProvider>(),
                        provider.GetRequiredService<IDropProvider>(),
                        provider.GetRequiredService<IServerBase>(),
                        "test_map", new Coordinates(), 1024, 1024, null, provider),
                    new RemoteMap(info.Arg<IWorld>()!, "remote_map", new Coordinates(REMOTE_X, 0), 1, 1)
                ]);
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ICacheManager), _ =>
            {
                var mock = Substitute.For<ICacheManager>();
                mock.KeysAsync("maps:*").Returns(returnThis);
                mock.Shared.KeysAsync(Arg.Any<string>()).Returns([]);
                mock.Subscribe().Returns(Substitute.For<IRedisSubscriber>());
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ICommandManager), null,
                (_, _) => Substitute.For<ICommandManager, ILoadable>(), ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(INpcShopProvider), null, (_, _) =>
            {
                var npcShopProvider = Substitute.For<INpcShopProvider, ILoadable>();
                npcShopProvider.Shops.Returns([]);
                return npcShopProvider;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ISpawnPointProvider), _ =>
            {
                var mock = Substitute.For<ISpawnPointProvider>();
                mock.GetSpawnPointsForMapAsync("test_map").Returns([
                        .. Enumerable
                            .Range(0, 1)
                            .Select(_ =>
                                new SpawnPoint
                                {
                                    Chance = 100,
                                    Type = ESpawnPointType.MONSTER,
                                    Monster = 42,
                                    X = 1,
                                    Y = 1,
                                    RangeX = 0,
                                    RangeY = 0
                                }
                            )
                    ]
                );
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IJobManager), _ =>
            {
                var mock = Substitute.For<IJobManager, ILoadable>();
                mock.Get(EPlayerClassGendered.NINJA_FEMALE).Returns(new Job());
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IMonsterManager), _ =>
            {
                var mock = Substitute.For<IMonsterManager, ILoadable>();
                mock.GetMonster(42).Returns(new MonsterData { Type = (byte)EEntityType.MONSTER });
                mock.GetMonsters().Returns([
                    new MonsterData { Type = (byte)EEntityType.MONSTER }
                ]);
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(TimeProvider), _ => _timeProvider, ServiceLifetime.Singleton))
            .AddSingleton(Substitute.For<IFileProvider>())
            .AddSingleton<EventSystem>()
            .BuildServiceProvider();
        _clock = _services.GetRequiredService<ServerClock>();
        var server = _services.GetRequiredService<IServerBase>();
        server.Clock.Returns(_clock);
        _world = ActivatorUtilities.CreateInstance<World>(_services);
        _gameServer =
            ActivatorUtilities.CreateInstance<GameServer>(_services); // for setting the singleton GameServer.Instance
    }

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_services.GetServices<ILoadable>().Select(x => x.LoadAsync()));
        await _world.InitAsync();

        var conn = Substitute.For<IGameConnection>();
        conn.BoundIpAddress.Returns(IPAddress.Loopback);
        conn.Server.Returns(_gameServer);
        var playerData = new PlayerData
        {
            Name = "TestPlayer", PlayerClass = EPlayerClassGendered.NINJA_FEMALE, PositionX = 1, PositionY = 1
        };
        _playerEntity = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _world, playerData, conn);
        _world.SpawnEntity(_playerEntity);
        _world.Update(Tick(0.2)); // spawn all entities
    }

    public async ValueTask DisposeAsync()
    {
        _playerEntity.Dispose();
        _gameServer.Dispose();
        await _services.DisposeDrainedAsync();
    }

    [Fact]
    public void World_Update()
    {
        _world.Update(Tick(0.2));
        Assert.True(true);
    }

    [Fact]
    public void Player_Update()
    {
        _playerEntity.Update(Tick(1));
        Assert.True(true);
    }

    [Fact]
    public async Task SpawnEntity_ConcurrentEnterGame_KeepsEveryPlayerWithAUniqueVidAsync()
    {
        // S1-53: EnterGameHandler runs on each connection's thread, so two logins at once wrote World._players (a
        // plain Dictionary) together and GenerateVid's ++_vid could hand out the same VID twice
        const int perThread = 1000;
        var ct = TestContext.Current.CancellationToken;
        await _world.LoadAsync(ct); // this World isn't the DI singleton, so no ILoadable placed test_map on the grid
        var conn = Substitute.For<IGameConnection>();
        conn.BoundIpAddress.Returns(IPAddress.Loopback);
        conn.Server.Returns(_gameServer);
        using var start = new Barrier(2);

        var players = await Task.WhenAll(Enumerable.Range(0, 2).Select(t => Task.Run(() =>
        {
            var spawned = new List<PlayerEntity>(perThread);
            start.SignalAndWait(ct);
            for (var i = 0; i < perThread; i++)
            {
                var data = new PlayerData
                {
                    Name = $"P{t}_{i}", PlayerClass = EPlayerClassGendered.NINJA_FEMALE, PositionX = 1, PositionY = 1
                };
                var player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _world, data, conn);
                _world.SpawnEntity(player); // what EnterGameHandler does after the vid is taken in the constructor
                spawned.Add(player);
            }

            return spawned;
        }, ct)));

        var all = players.SelectMany(x => x).ToList();
        all.Select(x => x.Vid).Should().OnlyHaveUniqueItems();
        _world.GetPlayers().Should().HaveCount(2 * perThread, "no login is lost");
        foreach (var player in all) _world.GetPlayer(player.Name).Should().BeSameAs(player);
        foreach (var player in all) player.Dispose();
    }

    [Fact]
    public async Task SpawnEntity_SameCharacterTwice_RefusesTheSecondAsync()
    {
        // S1-64: the second entity replaced the first in World._players and left it on the map as a ghost
        await _world.LoadAsync(TestContext.Current.CancellationToken); // places test_map on the grid
        _world.SpawnEntity(_playerEntity);
        _world.Update(Tick(0.2));
        var conn = Substitute.For<IGameConnection>();
        conn.BoundIpAddress.Returns(IPAddress.Loopback);
        conn.Server.Returns(_gameServer);
        using var second = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _world, new PlayerData
        {
            Name = "TestPlayer", PlayerClass = EPlayerClassGendered.NINJA_FEMALE, PositionX = 1, PositionY = 1
        }, conn);

        _world.SpawnEntity(second);
        _world.Update(Tick(0.2));

        _world.GetPlayer("TestPlayer").Should().BeSameAs(_playerEntity);
        _playerEntity.Map!.Entities.OfType<IPlayerEntity>().Should().ContainSingle().Which.Should()
            .BeSameAs(_playerEntity);
        conn.ReceivedWithAnyArgs(1).Close();
        _playerEntity.Connection.DidNotReceiveWithAnyArgs().Close();
    }

    [Fact]
    public async Task ARemoteMapWithNoHostYet_IsRefused_AndThePlayerIsToldAsync()
    {
        // S1-144: GetMapHost threw, out of the command or quest that warped, and out of a login that lists a character there
        await _world.LoadAsync(TestContext.Current.CancellationToken); // places the maps on the grid

        _world.GetMapHost((int)REMOTE_X + 100, 100).Port.Should().Be(0);

        _playerEntity.Teleport((int)REMOTE_X + 100, 100);
        _playerEntity.WarpTo.Should().BeNull();
        _playerEntity.Connection.Received(1).Send(Arg.Is<ChatOutcoming>(c => c.MessageType == ChatMessageType.INFO));
        _playerEntity.Connection.DidNotReceive().Send(Arg.Any<Warp>());
    }

    private TickContext Tick(double elapsedMilliseconds)
    {
        var delta = TimeSpan.FromMilliseconds(elapsedMilliseconds);
        _timeProvider.Advance(delta);
        var now = _clock.Now;
        return new TickContext(_clock, delta, now);
    }
}