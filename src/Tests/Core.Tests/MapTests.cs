using AwesomeAssertions;
using Core.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Types.Combat;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.Core.Event;
using QuantumCore.Game;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Networking;
using Xunit;

namespace Core.Tests;

public class MapTests
{
    private SpawnPoint[] _spawnPoints = [];
    private int _failingMonster; // the n-th monster to spawn from now on throws, once
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly ServerClock _clock;
    private readonly Map _map;
    private readonly Map _otherMap;
    private readonly IWorld _world;
    private readonly GameServer _gameServer;
    private readonly EventSystem _events;
    private readonly ILogger _logger = Substitute.For<ILogger>();

    public MapTests()
    {
        var npcShopProvider = Substitute.For<INpcShopProvider>();
        npcShopProvider.Shops.Returns([]);
        var provider = new ServiceCollection()
            .AddKeyedSingleton<IPacketManager>(HostingOptions.MODE_GAME, (_, _) => Substitute.For<IPacketManager>())
            .AddSingleton(Substitute.For<ICommandManager>())
            .AddSingleton<IMonsterManager>(_ =>
            {
                var mock = Substitute.For<IMonsterManager>();
                mock.GetMonster(Arg.Any<uint>()).Returns(call => _failingMonster > 0 && --_failingMonster == 0
                    ? throw new InvalidOperationException("no proto")
                    : new MonsterData { Id = call.Arg<uint>(), TranslatedName = "TestMonster" });
                return mock;
            })
            .AddSingleton(Substitute.For<IAnimationManager>())
            .AddSingleton<ICacheManager>(_ =>
            {
                var mock = Substitute.For<ICacheManager>();
                mock.Subscribe().Returns(Substitute.For<IRedisSubscriber>());
                mock.KeysAsync(Arg.Any<string>()).Returns(_ => []);
                return mock;
            })
            .AddSingleton(npcShopProvider)
            .AddSingleton(Substitute.For<IServerBase>())
            .AddSingleton(Substitute.For<IItemManager>())
            .AddSingleton(Substitute.For<IDropProvider>())
            .AddSingleton(Substitute.For<IMapAttributeProvider>())
            .AddSingleton<IAtlasProvider>(_ =>
            {
                var mock = Substitute.For<IAtlasProvider>();
                mock.GetAsync(Arg.Any<IWorld>()).Returns(_ => [_map!]);
                return mock;
            })
            .AddSingleton<TimeProvider>(_ => _timeProvider)
            .AddSingleton<ServerClock>(_ => new ServerClock(_timeProvider))
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddSingleton<ISpawnGroupProvider>(_ =>
            {
                var mock = Substitute.For<ISpawnGroupProvider>();
                mock.GetSpawnGroupsAsync().Returns(_ =>
                [
                    new SpawnGroup
                    {
                        Id = 101,
                        Name = "TestGroup1",
                        Leader = 101,
                        Members = [new SpawnMember { Id = 101 }, new SpawnMember { Id = 101 }]
                    }
                ]);
                mock.GetSpawnGroupCollectionsAsync().Returns(_ =>
                [
                    // equal items but only one will be spawned
                    new SpawnGroupCollection
                    {
                        Id = 101,
                        Name = "TestGroupCollection",
                        Groups = [new SpawnGroupCollectionMember { Id = 101, Probability = 0.99f }]
                    },
                    new SpawnGroupCollection
                    {
                        Id = 101,
                        Name = "TestGroupCollection",
                        Groups = [new SpawnGroupCollectionMember { Id = 101, Probability = 0.99f }]
                    }
                ]);
                return mock;
            })
            .AddSingleton<IWorld, World>()
            .AddSingleton<QuantumCore.API.Game.Party.IPartyManager, PartyManager>()
            .AddSingleton<ISpawnPointProvider>(_ =>
            {
                var mock = Substitute.For<ISpawnPointProvider>();
                mock.GetSpawnPointsForMapAsync(Arg.Any<string>()).Returns(_ => Task.FromResult(_spawnPoints));
                return mock;
            })
            .AddOptions<HostingOptions>(HostingOptions.MODE_GAME)
            .Configure(options =>
            {
                options.Port = 0;
                options.IpAddress = "127.0.0.1";
            })
            .Services
            .AddOptions<HostingOptions>().Services
            .AddQuantumCoreTestLogger()
            .AddSingleton<EventSystem>()
            .BuildServiceProvider();
        _clock = provider.GetRequiredService<ServerClock>();
        _gameServer = ActivatorUtilities.CreateInstance<GameServer>(provider);
        _events = provider.GetRequiredService<EventSystem>();
        var monsterManager = provider.GetRequiredService<IMonsterManager>();
        var animationManager = provider.GetRequiredService<IAnimationManager>();
        var cacheManager = provider.GetRequiredService<ICacheManager>();
        var spawnPointProvider = provider.GetRequiredService<ISpawnPointProvider>();
        var attributeProvider = provider.GetRequiredService<IMapAttributeProvider>();
        var dropProvider = provider.GetRequiredService<IDropProvider>();
        var server = provider.GetRequiredService<IServerBase>();
        server.Clock.Returns(_clock);
        _world = provider.GetRequiredService<IWorld>();
        _map = NewMap("Test");
        _otherMap = NewMap("Other");

        Map NewMap(string name) => new(monsterManager, animationManager, cacheManager, _world, _logger,
            spawnPointProvider, attributeProvider, dropProvider, server,
            name, new Coordinates(), 4096, 4096, null, provider);
    }

    [Fact]
    public async Task Spawn_SingleEntityAsync()
    {
        _spawnPoints =
        [
            new SpawnPoint
            {
                Type = ESpawnPointType.MONSTER,
                Monster = 101,
                X = 500,
                Y = 500,
                RespawnTime = 0,
            }
        ];
        await _world.LoadAsync(TestContext.Current.CancellationToken);
        await _world.InitAsync();
        var ctx = Tick();
        _events.Update(ctx);
        _world.Update(ctx); // spawn entities

        _map.Entities.Should().HaveCount(1);
        var entity = _map.Entities.ElementAt(0);
        var mob = entity.Should().BeOfType<MonsterEntity>().Subject;
        mob.Proto.Id.Should().Be(101);
    }

    [Fact]
    public async Task Spawn_GroupAsync()
    {
        _spawnPoints =
        [
            new SpawnPoint
            {
                Type = ESpawnPointType.GROUP,
                Monster = 101,
                X = 500,
                Y = 500,
                RespawnTime = 0,
            }
        ];
        await _world.LoadAsync(TestContext.Current.CancellationToken);
        await _world.InitAsync();
        var ctx = Tick();
        _events.Update(ctx);
        _world.Update(ctx); // spawn entities

        _map.Entities.Should().HaveCount(3);
        var mobs = _map.Entities.Should().AllBeOfType<MonsterEntity>().Subject;
        mobs.Should().AllSatisfy(x => x.Proto.Id.Should().Be(101));
    }

    [Fact]
    public async Task Spawn_GroupCollectionAsync()
    {
        _spawnPoints =
        [
            new SpawnPoint
            {
                Type = ESpawnPointType.GROUP_COLLECTION,
                Monster = 101,
                X = 500,
                Y = 500,
                RespawnTime = 0,
            }
        ];
        await _world.LoadAsync(TestContext.Current.CancellationToken);
        await _world.InitAsync();
        var ctx = Tick();
        _events.Update(ctx);
        _world.Update(ctx); // spawn entities

        _map.Entities.Should().HaveCount(3);
        var mobs = _map.Entities.Should().AllBeOfType<MonsterEntity>().Subject;
        mobs.Should().AllSatisfy(x => x.Proto.Id.Should().Be(101));
    }

    [Fact]
    public void Update_EntityThatThrowsEveryTick_DoesNotStopTheOthers()
    {
        // "Tick failed": an exception in one entity aborted the rest of the map, and the maps after it, every tick
        var broken = Entity(1);
        broken.When(x => x.Update(Arg.Any<TickContext>())).Do(_ => throw new InvalidOperationException("broken"));
        var healthy = Entity(2);
        _map.SpawnEntity(broken); // first, so it runs before the healthy one
        _map.SpawnEntity(healthy);

        for (var i = 0; i < 3; i++) _map.Update(Tick(10));

        healthy.Received(3).Update(Arg.Any<TickContext>());
        // logged, but at most once a second (the three ticks take far less)
        _logger.ReceivedCalls().Count(x => x.GetMethodInfo().Name == nameof(ILogger.Log) &&
                                          x.GetArguments()[0] is LogLevel.Error).Should().Be(1);
    }

    [Fact]
    public void Update_OnDespawnThatThrows_StillDisposesTheEntity()
    {
        var leaving = Substitute.For<IEntity, IDisposable>();
        leaving.Vid.Returns(1u);
        leaving.When(x => x.OnDespawn()).Do(_ => throw new InvalidOperationException("despawn"));
        _map.SpawnEntity(leaving);
        _map.Update(Tick(10));

        _map.DespawnEntity(leaving);
        _map.Update(Tick(10));

        ((IDisposable)leaving).Received(1).Dispose();
        _map.Entities.Should().BeEmpty();
    }

    [Fact]
    public void Update_DespawnThatThrows_StillTakesTheEntityOffTheMap()
    {
        // CI: PlayerEntity.Dispose threw in the tick and left the player in the quad tree and nearby lists
        var neighbour = Entity(1);
        var leaving = Substitute.For<IEntity, IDisposable>();
        leaving.Vid.Returns(2u);
        ((IDisposable)leaving).When(x => x.Dispose()).Do(_ => throw new InvalidOperationException("dispose"));
        leaving.NearbyEntities.Returns(new NearbyEntityList([neighbour]));
        _map.SpawnEntity(neighbour);
        _map.SpawnEntity(leaving);
        _map.Update(Tick(10));

        _map.DespawnEntity(leaving);
        _map.Update(Tick(10));

        _map.Entities.Should().ContainSingle().Which.Should().BeSameAs(neighbour);
        neighbour.Received().RemoveNearbyEntity(leaving);
        leaving.Map.Should().BeNull();
    }

    [Fact]
    public void AnEntityThatCannotBeShown_IsLeftOutOfTheViewOfWhoEnters_AndNothingElseIsLost()
    {
        var broken = new Probe(1) { ShowFails = true };
        var healthy = new Probe(2);
        _map.SpawnEntity(broken);
        _map.SpawnEntity(healthy);
        _map.Update(Tick(10));
        var first = new Probe(3, EEntityType.PLAYER);
        var second = new Probe(4, EEntityType.PLAYER);
        _map.SpawnEntity(first);
        _map.SpawnEntity(second);

        _map.Update(Tick(10));

        _map.Entities.Should().Equal(broken, healthy, first, second);
        first.Map.Should().BeSameAs(_map);
        first.NearbyEntities.Should().BeEquivalentTo([healthy, second]);
        second.NearbyEntities.Should().BeEquivalentTo([healthy, first]);
        healthy.NearbyEntities.Should().BeEquivalentTo([first, second]);
        broken.NearbyEntities.Should().BeEmpty("the two are out of each other's view, not one of them only");
        ErrorLogs().Should().Be(1, "the second failure came within the same second");

        broken.ShowFails = false;
        first.PositionX++;
        _map.Update(Tick(10));
        first.NearbyEntities.Should().Contain(broken, "it is tried again when the player moves");
        broken.NearbyEntities.Should().Equal(first);
    }

    [Fact]
    public void AnEntryThatFails_LeavesThePlayerOffTheMap_AndDisconnected()
    {
        var player = Substitute.For<IPlayerEntity>();
        // read after the player is in the quad tree: the entry stops halfway
        player.Type.Returns(_ => throw new InvalidOperationException("entry"));
        var next = new Probe(2, EEntityType.PLAYER);
        _map.SpawnEntity(player);
        _map.SpawnEntity(next);

        _map.Update(Tick(10));

        _map.Entities.Should().Equal(next);
        next.NearbyEntities.Should().BeEmpty("the one that failed is not in the quad tree either");
        player.LastQuadTree.Should().BeNull();
        player.DidNotReceive().Map = Arg.Any<IMap?>();
        player.Received(1).Disconnect();
        ErrorLogs().Should().Be(1);
    }

    [Fact]
    public void ADisconnectThatFailsAfterAnEntryThatFails_DoesNotStopTheTick()
    {
        var player = Substitute.For<IPlayerEntity>();
        player.Type.Returns(_ => throw new InvalidOperationException("entry"));
        player.When(x => x.Disconnect()).Do(_ => throw new InvalidOperationException("disconnect"));
        var next = new Probe(2, EEntityType.PLAYER);
        _map.SpawnEntity(player);
        _map.SpawnEntity(next);

        _map.Update(Tick(10));

        _map.Entities.Should().Equal(next);
        next.Updates.Should().Be(1);
        player.LastQuadTree.Should().BeNull();
        ErrorLogs().Should().Be(2, "the entry and the disconnect, each with its own error");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARespawnTimeOfZero_IsOneSecondOnlyAfterAnEntryThatFailedAsync(bool entryFails)
    {
        _spawnPoints =
        [
            new SpawnPoint { Type = ESpawnPointType.MONSTER, Monster = 101, X = 500, Y = 500, RespawnTime = 0 }
        ];
        await _world.LoadAsync(TestContext.Current.CancellationToken);
        await _world.InitAsync();
        // in the quad tree next to the monsters: who enters reads its type
        var neighbour = new Probe(uint.MaxValue) { PositionX = 50_000, PositionY = 50_000 };
        _map.SpawnEntity(neighbour);
        TickAll();
        Monsters().Should().ContainSingle();
        var vid = _world.GenerateVid(); // every monster made takes the next one

        neighbour.TypeFails = entryFails;
        _map.DespawnEntity(Monsters().Single());
        TickAll(); // it leaves
        for (var i = 0; i < 250; i++) TickAll();

        // the first comes back at once, as always; the ones after an entry that failed, once a second
        (_world.GenerateVid() - vid - 1).Should().Be(entryFails ? 3u : 1u);
        Monsters().Should().HaveCount(entryFails ? 0 : 1);

        neighbour.TypeFails = false;
        for (var i = 0; i < 101; i++) TickAll();
        var monster = Monsters().Should().ContainSingle().Subject;
        vid = _world.GenerateVid();
        _map.DespawnEntity(monster);
        TickAll();
        TickAll();
        (_world.GenerateVid() - vid - 1).Should().Be(1, "the pace is the one of the spawn point again");

        MonsterEntity[] Monsters() => [.. _map.Entities.OfType<MonsterEntity>()];

        void TickAll()
        {
            var ctx = Tick(10);
            _events.Update(ctx);
            _world.Update(ctx);
        }
    }

    [Fact]
    public void AMonsterWhoseEntryFails_LeavesAsAnyOther()
    {
        var broken = new Probe(1) { TypeFails = true };
        var next = new Probe(2, EEntityType.PLAYER);
        _map.SpawnEntity(broken);
        _map.SpawnEntity(next);

        _map.Update(Tick(10));

        _map.Entities.Should().Equal(next);
        broken.MapAtDespawn.Should().BeSameAs(_map, "its group is told to spawn again through the map");
        broken.Map.Should().BeNull();
        broken.LastQuadTree.Should().BeNull();
        broken.NearbyEntities.Should().BeEmpty();
        next.NearbyEntities.Should().BeEmpty();
    }

    [Fact]
    public void AMoveThatFails_LeavesNothingForTheNextMover()
    {
        // the same shared lists, when the move itself stops after it filled them
        const int far = 100_000;
        var healthy = new Probe(1);
        var mover = Substitute.For<IEntity>();
        mover.Type.Returns(EEntityType.PLAYER);
        mover.NearbyEntities.Returns(_ => throw new InvalidOperationException("move"));
        var elsewhere = new Probe(3, EEntityType.PLAYER) { PositionX = far };
        foreach (var entity in (IEntity[])[healthy, mover, elsewhere]) _map.SpawnEntity(entity);
        _map.Update(Tick(10));
        mover.PositionChanged.Returns(true);
        elsewhere.PositionX++;

        _map.Update(Tick(10));

        elsewhere.NearbyEntities.Should().BeEmpty();
        elsewhere.Updates.Should().Be(2);
        _map.Entities.Should().Contain(mover);
    }

    [Fact]
    public void AnEntityThatCannotBeHidden_StillLeavesEveryView_AndTheNextOneLeavesToo()
    {
        Probe[] viewers = [new(1, EEntityType.PLAYER), new(2, EEntityType.PLAYER)];
        var broken = new Probe(3) { HideFails = true };
        var next = new Probe(4);
        foreach (var entity in (Probe[])[.. viewers, broken, next]) _map.SpawnEntity(entity);
        _map.Update(Tick(10));
        viewers[1].NearbyEntities.Should().BeEquivalentTo([viewers[0], broken, next]);

        _map.DespawnEntity(broken);
        _map.DespawnEntity(next);
        _map.Update(Tick(10));

        _map.Entities.Should().Equal(viewers);
        viewers[0].NearbyEntities.Should().Equal(viewers[1]);
        viewers[1].NearbyEntities.Should().Equal(viewers[0]);
        broken.Map.Should().BeNull();
        broken.LastQuadTree.Should().BeNull();
        ErrorLogs().Should().Be(1);
    }

    [Fact]
    public void AMoveNextToAnEntityThatCannotBeShown_DoesNotReachTheViewOfTheNextMover()
    {
        // the lists of the move are shared by every entity: the ones left behind by a failure went to the next mover
        const int far = 100_000;
        var broken = new Probe(1) { ShowFails = true };
        var healthy = new Probe(2);
        var mover = new Probe(3, EEntityType.PLAYER) { PositionX = far };
        var elsewhere = new Probe(4, EEntityType.PLAYER) { PositionX = 2 * far };
        foreach (var entity in (Probe[])[broken, healthy, mover, elsewhere]) _map.SpawnEntity(entity);
        _map.Update(Tick(10));
        mover.PositionX = 0;
        elsewhere.PositionX++;

        _map.Update(Tick(10));
        elsewhere.PositionX++;
        _map.Update(Tick(10));

        mover.NearbyEntities.Should().Equal(healthy);
        healthy.NearbyEntities.Should().Equal(mover);
        broken.NearbyEntities.Should().BeEmpty();
        elsewhere.NearbyEntities.Should().BeEmpty();
        elsewhere.Updates.Should().Be(3, "it lost no tick");

        mover.PositionX = far;
        healthy.HideFails = true;
        _map.Update(Tick(10));
        mover.NearbyEntities.Should().BeEmpty();
        healthy.NearbyEntities.Should().BeEmpty();
        elsewhere.Updates.Should().Be(4);
    }

    [Theory]
    [InlineData(1, 3)] // the leader: nothing of the group is there
    [InlineData(2, 1)] // the leader is there and brings the group back when it dies: never a second one
    public async Task ARespawnThatFails_IsTriedAgain_WithoutDoubleMonstersAsync(int failingMonster, int expected)
    {
        _spawnPoints =
        [
            new SpawnPoint { Type = ESpawnPointType.GROUP, Monster = 101, X = 500, Y = 500, RespawnTime = 5 }
        ];
        await _world.LoadAsync(TestContext.Current.CancellationToken);
        await _world.InitAsync();
        _world.Update(Tick());
        foreach (var monster in _map.Entities.ToArray()) _map.DespawnEntity(monster);
        _world.Update(Tick());
        _map.Entities.Should().BeEmpty();

        _failingMonster = failingMonster;
        for (var i = 0; i < 4; i++)
        {
            var ctx = Tick(5000);
            _events.Update(ctx);
            _world.Update(ctx);
        }

        _map.Entities.Should().HaveCount(expected);
        _events.Count.Should().Be(0);
    }

    [Fact]
    public void GetEntity_FindsTheOnesOnTheMap_AndNoOther()
    {
        Probe[] entities = [new(1), new(2, EEntityType.PLAYER), new(3)];
        foreach (var entity in entities) _map.SpawnEntity(entity);
        _map.GetEntity(1).Should().BeNull("it enters in the next tick");

        _map.Update(Tick(10));

        foreach (var entity in entities) _map.GetEntity(entity.Vid).Should().BeSameAs(entity);
        _map.GetEntity(0).Should().BeNull();
        _map.GetEntity(99).Should().BeNull();

        _map.DespawnEntity(entities[1]);
        _map.GetEntity(2).Should().BeSameAs(entities[1], "it leaves in the next tick");
        _map.Update(Tick(10));

        _map.GetEntity(2).Should().BeNull();
        _map.GetEntity(1).Should().BeSameAs(entities[0]);
        _map.GetEntity(3).Should().BeSameAs(entities[2]);
        _map.Entities.Should().Equal([entities[0], entities[2]], "the updates keep the order of entry");
    }

    [Fact]
    public void GetEntity_DoesNotFindOneThatDidNotEnter()
    {
        var broken = new Probe(1) { TypeFails = true };
        var outside = new Probe(2) { PositionX = -1 };
        var next = new Probe(3, EEntityType.PLAYER);
        foreach (var entity in (Probe[])[broken, outside, next]) _map.SpawnEntity(entity);

        _map.Update(Tick(10));

        _map.GetEntity(1).Should().BeNull();
        _map.GetEntity(2).Should().BeNull();
        _map.GetEntity(3).Should().BeSameAs(next);
    }

    [Fact]
    public void GetEntity_AfterAChangeOfMap_FindsItOnlyOnTheNewOne()
    {
        var entity = new Probe(1, EEntityType.PLAYER);
        _map.SpawnEntity(entity);
        _map.Update(Tick(10));

        _map.DespawnEntity(entity);
        _map.Update(Tick(10));
        _otherMap.SpawnEntity(entity);
        _otherMap.Update(Tick(10));

        _map.GetEntity(1).Should().BeNull();
        _otherMap.GetEntity(1).Should().BeSameAs(entity);
    }

    [Fact]
    public void GetEntity_WithARepeatedVid_KeepsTheFirst_WhenTheOtherLeaves()
    {
        // World.GenerateVid never repeats one, but an entity that leaves must not take another's place with it
        var first = new Probe(1);
        var second = new Probe(1);
        _map.SpawnEntity(first);
        _map.SpawnEntity(second);
        _map.Update(Tick(10));
        _map.GetEntity(1).Should().BeSameAs(first);

        _map.DespawnEntity(second);
        _map.Update(Tick(10));

        _map.GetEntity(1).Should().BeSameAs(first);
        _map.Entities.Should().Equal(first);
    }

    private int ErrorLogs() => _logger.ReceivedCalls().Count(x =>
        x.GetMethodInfo().Name == nameof(ILogger.Log) && x.GetArguments()[0] is LogLevel.Error);

    /// <summary>A real entity (its views, its place in the quad tree) that others may fail to show or hide</summary>
    private sealed class Probe(uint vid, EEntityType type = EEntityType.MONSTER)
        : Entity(Substitute.For<IAnimationManager>(), vid)
    {
        public bool ShowFails { get; set; }
        public bool HideFails { get; set; }
        public int Updates { get; private set; }

        /// <summary>Read after the entity is in the quad tree: its entry stops halfway</summary>
        public bool TypeFails { get; set; }
        public IMap? MapAtDespawn { get; private set; }

        public override EEntityType Type => TypeFails ? throw new InvalidOperationException("entry") : type;
        public override byte HealthPercentage => 100;
        public override void Update(TickContext ctx) => Updates++;

        protected override void OnNewNearbyEntity(IEntity entity)
        {
            if (type == EEntityType.PLAYER) entity.ShowEntity(null!);
        }

        protected override void OnRemoveNearbyEntity(IEntity entity)
        {
            if (type == EEntityType.PLAYER) entity.HideEntity(null!);
        }

        public override void ShowEntity(IConnection connection)
        {
            if (ShowFails) throw new InvalidOperationException("show");
        }

        public override void HideEntity(IConnection connection)
        {
            if (HideFails) throw new InvalidOperationException("hide");
        }

        public override void OnDespawn() => MapAtDespawn = Map;

        public override EBattleType GetBattleType() => EBattleType.MELEE;
        public override int GetMinDamage() => 0;
        public override int GetMaxDamage() => 0;
        public override int GetBonusDamage() => 0;
        public override uint GetPoint(EPoint point) => 0;

        public override void SetPoint(EPoint point, uint value)
        {
        }

        public override void AddPoint(EPoint point, int value)
        {
        }
    }

    private static IEntity Entity(uint vid)
    {
        var entity = Substitute.For<IEntity>();
        entity.Vid.Returns(vid);
        return entity;
    }

    private TickContext Tick(double elapsedMilliseconds = 0)
    {
        var delta = TimeSpan.FromMilliseconds(elapsedMilliseconds);
        _timeProvider.Advance(delta);
        var now = _clock.Now;
        return new TickContext(_clock, delta, now);
    }
}