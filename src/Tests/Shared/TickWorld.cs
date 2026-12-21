using Core.Persistence.Extensions;
using Game.Caching.Extensions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.World;
using QuantumCore.API;
using QuantumCore.Caching.Extensions;
using QuantumCore.Core.Event;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Services;
using QuantumCore.Game.World.Entities;
using QuantumCore.Game.World;
using QuantumCore.Game;
using QuantumCore.Networking;
using QuantumCore;
using System.Net;

namespace QuantumCore.Tests;

/// <summary>
/// A world with one map, <c>mobs</c> monsters and <c>players</c> players among them, ticked by hand. Linked into
/// Game.Benchmarks (World_Tick) and Game.Tests (the allocation guard), so both measure the same tick.
/// </summary>
internal sealed class TickWorld : IDisposable
{
    private readonly World _world;
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly ServerClock _clock;
    private readonly GameServer _server;
    private static readonly string[] returnThis = ["maps:test_map"];
    // an in-memory database, alive while this connection is open: no file the write-behind could keep open
    private readonly SqliteConnection _db = new($"Data Source=qc-tick-{Guid.NewGuid():N};Mode=Memory;Cache=Shared");

    public IReadOnlyList<FakeConnection> Connections { get; }
    public IReadOnlyList<PlayerEntity> Players { get; }
    private readonly ErrorCounter _logs = new();

    /// <summary>Errors and exceptions logged so far: a broken fixture throws on every tick and every hit</summary>
    public int LoggedErrors => _logs.Count;

    /// <summary>The first ten of them</summary>
    public IEnumerable<string> FirstErrors => _logs.First;
    private readonly IServiceProvider _services;

    /// <summary>A service of this world (the tick's handlers, its thread marker)</summary>
    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    /// <param name="mobs">Monsters</param>
    /// <param name="players">Players among them</param>
    /// <param name="affectsPerPlayer">Endless affects on each player (what GetPoint and GetBonus walk)</param>
    /// <param name="items">The protos instead of the real ItemManager (which finds no files here)</param>
    /// <param name="unpacedAttacks">
    /// No limit on how fast a player hits (S2-04): for tests that hit with no game time between the hits
    /// </param>
    /// <param name="settings">More configuration, such as Game:Battle options</param>
    /// <param name="data">The game data instead of none (nothing is loaded from it but what the test loads)</param>
    /// <param name="spreadMobs">
    /// The monsters all over the map, as crowded as the fullest real maps (about 4000 on 6 × 6 map units), walking at a
    /// run animation's speed on ground with attributes, instead of all around the players and arriving at once
    /// </param>
    /// <param name="dice">Every roll of the game, instead of the crypto one</param>
    public TickWorld(int mobs, int players, int affectsPerPlayer = 0, IItemManager? items = null,
        bool unpacedAttacks = false, IReadOnlyDictionary<string, string?>? settings = null, IFileProvider? data = null,
        bool spreadMobs = false, Random? dice = null)
    {
        _db.Open();
        // spawn units (x100) from the centre: 0 = all at the same point; 4000 monsters = 6 map units (1536) across
        var spread = spreadMobs ? (int)(768 * Math.Sqrt(mobs / 4000d)) : 0;
        var centre = 500 + spread;
        var values = new Dictionary<string, string?>
        {
            // the players' periodic save goes through the write-behind queue, off the tick
            { "Database:Provider", "sqlite" }, { "Database:ConnectionString", _db.ConnectionString },
            // the benchmarks squeeze game time (PlayerMove: 100 ms per op), so the 30 s snapshot saved every player
            // every 300 ops and measured the database (another thread, counted by the memory diagnoser), not the tick
            { "Game:PlayerSnapshotSeconds", "86400" },
        };
        // the pace's limit is the motion × 100 / (3 × this + the attack speed): 0 ms with this
        if (unpacedAttacks) values["Game:Battle:SpeedHackLimitBonus"] = "1000000";
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>()) values[key] = value;
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var collection = new ServiceCollection()
            .AddLogging()
            .AddSingleton<IConfiguration>(_ => config)
            .AddCoreServices(config)
            .AddQuantumCoreCaching()
            .AddGameCaching()
            .AddQuantumCoreDatabase(HostingOptions.MODE_GAME)
            .AddGameServices()
            .Replace(new ServiceDescriptor(typeof(IAtlasProvider), provider =>
            {
                var mock = Substitute.For<IAtlasProvider>();
                mock.GetAsync(Arg.Any<IWorld>()).Returns(callInfo =>
                [
                    new Map(provider.GetRequiredService<IMonsterManager>(),
                        provider.GetRequiredService<IAnimationManager>(),
                        provider.GetRequiredService<ICacheManager>(), callInfo.Arg<IWorld>()!,
                        provider.GetRequiredService<ILogger<Map>>(),
                        provider.GetRequiredService<ISpawnPointProvider>(),
                        provider.GetRequiredService<IMapAttributeProvider>(),
                        provider.GetRequiredService<IDropProvider>(),
                        provider.GetRequiredService<IServerBase>(),
                        "test_map", new Coordinates(), 1024, 1024, null, provider
                    )
                ]);

                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ICacheManager), _ =>
            {
                var mock = Substitute.For<ICacheManager>();
                mock.KeysAsync("maps:*").Returns(returnThis);
                mock.Subscribe().Returns(Substitute.For<IRedisSubscriber>());
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ISpawnPointProvider), _ =>
            {
                var mock = Substitute.For<ISpawnPointProvider>();
                mock.GetSpawnPointsForMapAsync("test_map").Returns([
                        .. Enumerable
                            .Range(0, mobs)
                            .Select(_ =>
                                new SpawnPoint
                                {
                                    Chance = 100,
                                    Type = ESpawnPointType.MONSTER,
                                    Monster = 42,
                                    // spawn units (x100): 495..505 after the random offset, far from the (0,0) edge: a random move there
                                    // would go negative and throw in Coordinates (checked uint), timing the exception path
                                    X = centre,
                                    Y = centre,
                                    RangeX = spread,
                                    RangeY = spread
                                }
                            )
                    ]
                );
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(ServiceDescriptor.Singleton<IJobManager>(new FakeJobManager())) // read on every hit
            .Replace(new ServiceDescriptor(typeof(IMonsterManager), _ =>
            {
                var mock = Substitute.For<IMonsterManager>();
                mock.GetMonster(42).Returns(TestMonster());
                return mock;
            }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(TimeProvider), _ => _timeProvider, ServiceLifetime.Singleton))
            .AddSingleton<EventSystem>()
            .AddSingleton(data ?? new NullFileProvider()) // no game data: ItemManager & co. find no files
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IServerBase>(provider => new FakeServer(provider.GetRequiredService<ServerClock>()))
            .AddSingleton<ILoggerProvider>(_logs); // after AddCoreServices: it clears the providers before it
        if (items is not null) collection.Replace(ServiceDescriptor.Singleton(items));
        if (dice is not null) collection.Replace(ServiceDescriptor.Singleton(dice));
        if (spreadMobs)
        {
            collection.Replace(ServiceDescriptor.Singleton<IAnimationManager>(new FakeRun()));
            collection.Replace(ServiceDescriptor.Singleton<IMapAttributeProvider>(new FakeOpenGround()));
        }

        var services = collection.BuildServiceProvider();
        _services = services;
        using (var scope = services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<GameDbContext>().Database.EnsureCreated();
        }

        _clock = services.GetRequiredService<ServerClock>();
        _world = ActivatorUtilities.CreateInstance<World>(services);
        _server = ActivatorUtilities
            .CreateInstance<GameServer>(services); // for setting the singleton GameServer.Instance
#pragma warning disable VSTHRD002 // await
        _world.LoadAsync().Wait();
        _world.InitAsync().Wait(); // spawns the monsters; without it the mob counts measured an empty map
#pragma warning restore VSTHRD002

        var connections = new List<FakeConnection>();
        var entities = new List<PlayerEntity>();
        foreach (var i in Enumerable.Range(0, players))
        {
            var player = new PlayerData
            {
                // among the mobs (49500..50500), so their moves reach the players' connections (the broadcast)
                Name = i.ToString(), PlayerClass = EPlayerClassGendered.NINJA_FEMALE, PositionX = centre * 100,
                PositionY = centre * 100
            };
            var conn = new FakeConnection(services.GetRequiredService<IServerBase>());
            connections.Add(conn);
#pragma warning disable CA2000 // dispose
            var entity = ActivatorUtilities.CreateInstance<PlayerEntity>(services, _world, player, conn);
#pragma warning restore CA2000
            conn.Player = entity;
            for (var a = 0; a < affectsPerPlayer; a++)
            {
                // half on the max HP/SP the regeneration reads, half elsewhere: both are walked by GetBonus
                var applyOn = (a % 4) switch
                {
                    0 => EApplyType.MAX_HP, 1 => EApplyType.MAX_SP_PCT, 2 => EApplyType.ATTACK_SPEED, _ => EApplyType.STR
                };
                entity.AddAffect((uint)(200 + a), applyOn, 1, 0, 0, 0);
            }

            entities.Add(entity);
            _world.SpawnEntity(entity);
        }

        foreach (var e in _world.GetMapAt(0, 0)!.Entities)
        {
            e.Goto(50000, 50000, Context(0).Timestamp); // the centre of the crowd, not (0,0): see the spawn point
        }

        _world.Update(Context(0.2)); // spawn entities
        var spawned = _world.GetMapAt(0, 0)!.Entities.Count;
        if (spawned != mobs + players)
        {
            // a setup that spawns nothing still runs and reports a fast, meaningless tick
            throw new InvalidOperationException($"{spawned} entities on the map, expected {mobs + players}");
        }
        Connections = connections;
        Players = entities;
    }

    /// <summary>
    /// A whole monster, as the mob_proto has them. With only its type, every hit made it answer with an empty
    /// DamageRange (IndexOutOfRangeException, caught and logged by the map), and the benchmarks measured that.
    /// </summary>
    private static MonsterData TestMonster() => new()
    {
        Id = 42, Name = "test_mob", TranslatedName = "Test mob", Type = EEntityType.MONSTER,
        BattleType = EBattleType.MELEE, Level = 10, Size = 1, Experience = 100, Hp = 1000, RegenDelay = 3,
        RegenPercentage = 5, Defence = 10, St = 10, Dx = 10, Ht = 10, Iq = 10, DamageRange = [10, 20],
        AttackSpeed = 100, MoveSpeed = 100, AggressiveSight = 2000, AttackRange = 150, Enchantments = new byte[6],
        Resists = new byte[11], DamageMultiply = 1,
    };

    public void Tick(double elapsedMilliseconds = 0.2) => _world.Update(Context(elapsedMilliseconds));

    /// <summary>A whole tick of the server: the timed events (affects, respawns) and then the world</summary>
    /// <param name="elapsedMilliseconds">Since the last tick</param>
    /// <param name="maxDelta">The most game time a late tick counts (500 ms in the server)</param>
    public void ServerTick(double elapsedMilliseconds, double maxDelta = 500)
    {
        var ctx = Context(elapsedMilliseconds);
        ctx = new TickContext(ctx.Clock, TimeSpan.FromMilliseconds(Math.Min(elapsedMilliseconds, maxDelta)),
            ctx.Timestamp);
        Get<EventSystem>().Update(ctx);
        _world.Update(ctx);
    }

    /// <summary>A monster on the map, for tests that move one by hand (no dice).</summary>
    public IEntity AnyMonster => _world.GetMapAt(0, 0)!.Entities.First(e => e.Type == EEntityType.MONSTER);

    /// <summary>The monsters on the map</summary>
    public IReadOnlyList<MonsterEntity> Monsters => _world.GetMapAt(0, 0)!.Entities.OfType<MonsterEntity>().ToList();

    public ServerTimestamp Now => _clock.Now;

    private TickContext Context(double elapsedMilliseconds)
    {
        var delta = TimeSpan.FromMilliseconds(elapsedMilliseconds);
        _timeProvider.Advance(delta);
        var now = _clock.Now;
        return new TickContext(_clock, delta, now);
    }

    public void Dispose()
    {
        _server.Dispose();
        _db.Dispose();
        _logs.Dispose();
    }
}

// Hand-written fakes for what the tick touches. NSubstitute records every call it receives (an object per call),
// which the memory diagnoser then counted as the server's allocations.

/// <summary>One job for every player</summary>
internal sealed class FakeJobManager : IJobManager
{
    private readonly Job _job = new();
    public Job? Get(EPlayerClassGendered playerClass) => _job;
}

/// <summary>Everyone runs 500 units a second</summary>
internal sealed class FakeRun : IAnimationManager
{
    private readonly Animation _run = new(1, 0, -500, 0);
    public Animation? GetAnimation(uint id, AnimationType type, AnimationSubType subType) => _run;
}

/// <summary>Ground with attributes, all of it free to walk on</summary>
internal sealed class FakeOpenGround : IMapAttributeProvider, IMapAttributeSet
{
    public Task<IMapAttributeSet?> GetAttributesAsync(string mapName, Coordinates position, uint mapWidth,
        uint mapHeight, CancellationToken cancellationToken = default) => Task.FromResult<IMapAttributeSet?>(this);

    public EMapAttributes GetAttributesAt(Coordinates coords) => EMapAttributes.NONE;
}

/// <summary>Counts what is logged at Error or above, or with an exception, whatever the category</summary>
internal sealed class ErrorCounter : ILoggerProvider, ILogger
{
    private int _count;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _first = new();
    public int Count => Volatile.Read(ref _count);

    /// <summary>The first errors, for a failing test's message</summary>
    public IEnumerable<string> First => _first;
    public ILogger CreateLogger(string categoryName) => this;
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    // The logger does not ask the provider's IsEnabled: Log gets every level the host lets through (Information and
    // up), so an exception logged at Information counts too (S1-130). ponytail: Debug and Trace stay below the host's
    // minimum and do not count; letting them through would make every LogDebug of the tick allocate (the refused
    // hits' allocation tests), and an exception logged only in Debug is not an operational error
    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning; // a warning may carry an exception

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (logLevel < LogLevel.Error && exception is null) return;
        if (Interlocked.Increment(ref _count) <= 10) _first.Enqueue(formatter(state, exception) + " " + exception?.GetType().Name);
    }

    public void Dispose() { }
}

/// <summary>Only the clock is used by the tick (the maps read it on every mob move).</summary>
internal sealed class FakeServer(ServerClock clock) : IServerBase
{
    public ServerClock Clock { get; } = clock;
    public IPAddress IpAddress => IPAddress.Loopback;
    public IPAddress AdvertisedIpAddress => IPAddress.Loopback;
    public ushort Port => 0;
    public Task Listening => Task.CompletedTask;
    public void RemoveConnection(IConnection connection) { }
    public Task CallListenerAsync(IConnection connection, IPacketSerializable packet) => Task.CompletedTask;
    public void CallConnectionListener(IConnection connection) { }
}

/// <summary>Drops every packet: the broadcast is measured up to the connection, not the socket.</summary>
internal sealed class FakeConnection(IServerBase server) : IGameConnection
{
    public Guid Id { get; } = Guid.NewGuid();
    public EPhase Phase { get; set; }
    public IPAddress RemoteIpAddress => IPAddress.Loopback;
    public Task? ExecuteTask => Task.CompletedTask;
    public IServerBase Server { get; } = server;
    public IPAddress BoundIpAddress => IPAddress.Loopback;
    public Guid? AccountId { get; set; }
    public string Username { get; set; } = "";
    public IPlayerEntity? Player { get; set; }
    public string Locale { get; set; } = "en";
    public uint SessionKey { get; set; }
    public bool WarpPending { get; set; }
    public int Sent { get; private set; }

    /// <summary>When set, the type of every packet sent (allocates: not for the allocation tests)</summary>
    public List<Type>? Log { get; set; }

    /// <summary>When set, every packet sent (allocates too)</summary>
    public List<object>? Packets { get; set; }

    /// <summary>The server closed this connection (the abuse counters)</summary>
    public bool Closed { get; private set; }

    public void Close(bool expected = true) => Closed = true;

    public void Send<T>(T packet) where T : IPacketSerializable
    {
        Sent++;
        Log?.Add(typeof(T));
        Packets?.Add(packet);
    }
    public Task StartAsync(CancellationToken token = default) => Task.CompletedTask;
    public bool HandleHandshake(GcHandshakeData handshake) => true;
}
