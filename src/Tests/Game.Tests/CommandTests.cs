using System.Net;
using System.Text;
using AutoBogus;
using AwesomeAssertions;
using CsCheck;
using AwesomeAssertions.Equivalency;
using Bogus;
using Game.Tests.Extensions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Skills;
using QuantumCore.Core.Event;
using QuantumCore.Core.Packets;
using QuantumCore.Extensions;
using QuantumCore.Game.Commands;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Services;
using QuantumCore.Game.Skills;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Networking;
using QuantumCore.Game;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.Game.PacketHandlers;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.PacketHandlers.Loading;

// cannot cast MockedGameConnection to IGameConnection ???
#pragma warning disable CS8602

namespace Game.Tests;

// Custom mock instead of Mock<T> because IPacketSerializable for IGameConnection.Send<T> cannot be used as generic
// parameter
internal sealed class MockedGameConnection : IGameConnection
{
    public readonly List<ChatOutcoming> SentMessages = [];
    public readonly List<GcPhase> SentPhases = [];
    public readonly List<object> SentPackets = [];

    /// <summary>The thread each packet was sent from (S1-60: the tick's, for what runs on it)</summary>
    public readonly List<int> SentOn = [];
    public Guid Id { get; }
    public EPhase Phase { get; set; }
    public Task ExecuteTask { get; } = null!;
    public uint SessionKey { get; set; }
    public bool WarpPending { get; set; }

    /// <summary>The thread Close ran on</summary>
    public TaskCompletionSource<int> Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Close(bool expected = true)
    {
        Closed.TrySetResult(Environment.CurrentManagedThreadId);
    }

    public void Send<T>(T packet) where T : IPacketSerializable
    {
        // ReSharper disable once SuspiciousTypeConversion.Global
        if (packet is ChatOutcoming chat)
        {
            SentMessages.Add(chat);
        }
        else if (packet is GcPhase phase)
        {
            SentPhases.Add(phase);
        }

        SentPackets.Add(packet);
        SentOn.Add(Environment.CurrentManagedThreadId);
    }

    public Task StartAsync(CancellationToken token = default)
    {
        return Task.CompletedTask;
    }

    public IServerBase Server { get; } = Substitute.For<IServerBase>();
    public IPAddress BoundIpAddress { get; } = IPAddress.Loopback;
    public IPAddress RemoteIpAddress { get; } = IPAddress.Loopback;
    public Guid? AccountId { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = "";
    public string Locale { get; set; } = "";
    public IPlayerEntity? Player { get; set; }

    public bool HandleHandshake(GcHandshakeData handshake)
    {
        return true;
    }
}

public class CommandTests : IAsyncLifetime
{
    private readonly ICommandManager _commandManager;
    private readonly IGameConnection _connection;
    private readonly ServiceProvider _services;
    private readonly IPlayerEntity _player;
    private readonly IItemManager _itemManager;
    private readonly Faker<PlayerData> _playerDataFaker;
    private readonly IGameServer _gameServer;
    private readonly ISkillManager _skillManager;
    private readonly AsyncServiceScope _scope;
    private readonly GameDbContext _db;
    private readonly FakeTimeProvider _timeProvider = new();
    private readonly ServerClock _clock;

    public CommandTests()
    {
        _playerDataFaker = new AutoFaker<PlayerData>()
            .RuleFor(x => x.Name, r => r.Name.FirstName()) // Mostly due to command param handling
            .RuleFor(x => x.Level, _ => (byte)1)
            .RuleFor(x => x.Id, _ => 1u)
            .RuleFor(x => x.Iq, _ => (byte)1)
            .RuleFor(x => x.St, _ => (byte)1)
            .RuleFor(x => x.Ht, _ => (byte)1)
            .RuleFor(x => x.Dx, _ => (byte)1)
            .RuleFor(x => x.Gold, _ => (uint)0)
            .RuleFor(x => x.Empire, _ => EEmpire.CHUNJO)
            .RuleFor(x => x.Experience, _ => (uint)0)
            .RuleFor(x => x.PositionX, _ => (int)(10 * Map.MAP_UNIT))
            .RuleFor(x => x.PositionY, _ => (int)(26 * Map.MAP_UNIT))
            .RuleFor(x => x.PlayTime, _ => 0u)
            .RuleFor(x => x.SkillGroup, _ => ESkillGroup.BRANCH_A)
            .RuleFor(x => x.PlayerClass, _ => EPlayerClassGendered.WARRIOR_MALE)
            .Ignore(x => x.Health)
            .Ignore(x => x.Mana)
            .RuleFor(x => x.RandomHp, _ => 0u) // level 1: no level-up draws yet
            .RuleFor(x => x.RandomSp, _ => 0u);
        var monsterManagerMock = Substitute.For<IMonsterManager, ILoadable>();
        monsterManagerMock.GetMonster(Arg.Any<uint>()).Returns(callerInfo =>
            new AutoFaker<MonsterData>()
                .RuleFor(x => x.Id, _ => callerInfo.Arg<uint>())
                .RuleFor(x => x.Type, _ => EEntityType.MONSTER)
                .Generate());
        monsterManagerMock.GetMonsters().Returns([]);
        var experienceManagerMock = Substitute.For<IExperienceManager, ILoadable>();
        experienceManagerMock.GetNeededExperience(Arg.Any<byte>()).Returns(1000u);
        experienceManagerMock.MaxLevel.Returns((byte)100);
        var jobManagerMock = Substitute.For<IJobManager>();
        jobManagerMock.Get(Arg.Any<EPlayerClassGendered>()).Returns(new Job());
        var itemManagerMock = Substitute.For<IItemManager, ILoadable>();
        itemManagerMock.GetItem(Arg.Any<uint>()).Returns(call => new AutoFaker<ItemData>()
            .RuleFor(x => x.Id, new Func<Faker, ItemData, uint>((faker, data) => call.Arg<uint>()))
            .RuleFor(x => x.Size, _ => (byte)1)
            .RuleFor(x => x.WearFlags, _ => (byte)EWearFlags.WEAPON)
            .RuleFor(x => x.Values, _ =>
            [
                0,
                0,
                0,
                10,
                16,
                0
            ])
            .Generate());
        var cacheManagerMock = Substitute.For<ICacheManager>();
        var redisListWrapperMock = Substitute.For<IRedisListWrapper<Guid>>();
        var redisSubscriberWrapperMock = Substitute.For<IRedisSubscriber>();
        redisListWrapperMock.RangeAsync(Arg.Any<int>(), Arg.Any<int>())
            .Returns([PermGroup.OperatorGroup]);
        cacheManagerMock.KeysAsync(Arg.Any<string>()).Returns([]);
        cacheManagerMock.Shared.KeysAsync(Arg.Any<string>()).Returns([]);
        cacheManagerMock.CreateList<Guid>(Arg.Any<string>()).Returns(redisListWrapperMock);
        cacheManagerMock.Subscribe().Returns(redisSubscriberWrapperMock);
        _skillManager = Substitute.For<ISkillManager, ILoadable>();
        var fileProvider = Substitute.For<IFileProvider>();
        fileProvider.GetFileInfo("maps/map_b2/Town.txt").Returns(_ =>
        {
            var fileInfo = Substitute.For<IFileInfo>();
            fileInfo.Exists.Returns(true);
            fileInfo.CreateReadStream().Returns(new MemoryStream([.. "675 1413"u8]));
            return fileInfo;
        });
        fileProvider.GetFileInfo("atlasinfo.txt").Returns(_ =>
        {
            var fileInfo = Substitute.For<IFileInfo>();
            fileInfo.Exists.Returns(true);
            fileInfo.CreateReadStream().Returns(new MemoryStream(Encoding.UTF8.GetBytes(
                $"map_a2	{Map.MAP_UNIT * 10}	{Map.MAP_UNIT * 26}	6	6\n" +
                $"map_b2	{Map.MAP_UNIT * 10}	{Map.MAP_UNIT * 26}	6	6")));
            return fileInfo;
        });
        var npcShopProvider = Substitute.For<INpcShopProvider, ILoadable>();
        npcShopProvider.Shops.Returns([]);
        _services = new ServiceCollection()
            .AddCoreServices(new ConfigurationBuilder().Build())
            .AddGameServices()
            .AddSingleton(Substitute.For<IServerBase>())
            .AddQuantumCoreTestLogger()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .Replace(new ServiceDescriptor(typeof(TimeProvider), _ => _timeProvider, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IItemRepository), _ => Substitute.For<IItemRepository>(),
                ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ICommandPermissionRepository),
                _ =>
                {
                    var mock = Substitute.For<ICommandPermissionRepository>();
                    mock.GetGroupsForPlayerAsync(Arg.Any<uint>()).Returns([PermGroup.OperatorGroup]);
                    return mock;
                }, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IPlayerRepository), _ => Substitute.For<IPlayerRepository>(),
                ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IPlayerSkillsRepository),
                _ => Substitute.For<IPlayerSkillsRepository>(),
                ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IMonsterManager), _ => monsterManagerMock, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IItemManager), _ => itemManagerMock, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ICacheManager), _ => cacheManagerMock, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IGuildManager), _ => Substitute.For<IGuildManager>(),
                ServiceLifetime.Scoped))
            .Replace(new ServiceDescriptor(typeof(INpcShopProvider), _ => npcShopProvider, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => experienceManagerMock,
                ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(ISkillManager), _ => _skillManager, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => fileProvider, ServiceLifetime.Singleton))
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
                .AddQuantumCoreDefaults()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "Database:Provider", "sqlite" },
                    { "Database:ConnectionString", "Data Source=commands.db" },
                    { "Game:Commands:StrictMode", "true" },
                    { "maps:0", "map_a2" },
                    { "maps:1", "map_b2" },
                })
                .Build())
            .AddSingleton(Substitute.For<IDbPlayerRepository>())
            .AddSingleton(Substitute.For<IDbPlayerSkillsRepository>())
            .AddSingleton<IGameConnection>(_ => new MockedGameConnection())
            .AddSingleton<IPlayerEntity, PlayerEntity>()
            .AddSingleton(_ => _playerDataFaker.Generate())
            .AddSingleton(Substitute.For<IGameServer>())
            .AddSingleton<EventSystem>()
            .BuildServiceProvider();
        _itemManager = _services.GetRequiredService<IItemManager>();
        _commandManager = _services.GetRequiredService<ICommandManager>();
        _commandManager.Register("QuantumCore.Game.Commands", typeof(SpawnCommand).Assembly);
        _connection = _services.GetRequiredService<IGameConnection>();

        _clock = _services.GetRequiredService<ServerClock>();
        _connection.Server.Clock.Returns(_clock);
        _services.GetRequiredService<IServerBase>().Clock.Returns(_clock);
        // a warp (/tp, /tphere) sends this address; a substitute would return null
        _services.GetRequiredService<IServerBase>().AdvertisedIpAddress.Returns(IPAddress.Loopback);

        _player = _services.GetRequiredService<IPlayerEntity>();
        _player.Player.PlayTime = 0;
        _connection.Player = _player;
        _gameServer = _services.GetRequiredService<IGameServer>();
        _scope = _services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<GameDbContext>();
    }

    public async ValueTask InitializeAsync()
    {
        await _db.Database.EnsureDeletedAsync();
        await _db.Database.EnsureCreatedAsync();
        await _player.LoadAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _scope.DisposeAsync();
        await _services.DisposeDrainedAsync();
    }

    [Fact]
    public async Task ClearInventoryCommandAsync()
    {
        await _player.Inventory.PlaceItemAsync(new ItemInstance { Count = 1, ItemId = 1 });

        Assert.NotEmpty(_player.Inventory.Items);
        await _commandManager.HandleAsync(_connection, "/ip");

        Assert.Empty(_player.Inventory.Items);
    }

    [Fact]
    public async Task ClearInventoryCommand_TakesTheWornShieldToo()
    {
        var equipment = _player.Inventory.EquipmentWindow;
        var position = (ushort)(_player.Inventory.Size + (long)EquipmentSlot.SHIELD);
        equipment.SetItem(new ItemInstance { Count = 1, ItemId = 1, Window = WindowType.INVENTORY, Position = position }).Should().BeTrue();

        await _commandManager.HandleAsync(_connection, "/ip");

        equipment.Shield.Should().BeNull("every worn slot is cleared, the shield had been left out");
    }

    [Fact]
    public void RollInclusive_DrawsFromTheEntitysRandom()
    {
        using var player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());

        player.Random = FixedRandom.Lowest;
        player.RollInclusive(1, 100).Should().Be(1);
        player.Random = FixedRandom.Highest;
        player.RollInclusive(1, 100).Should().Be(100, "both ends are included");
    }

    [Fact]
    public async Task CommandTeleportToAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);
        world.Update(Tick()); // spawn entities
        player2.Move((int)(11 * Map.MAP_UNIT), (int)(27 * Map.MAP_UNIT));

        Assert.Equal((int)(10 * Map.MAP_UNIT), _player.PositionX);
        Assert.Equal((int)(26 * Map.MAP_UNIT), _player.PositionY);

        await _commandManager.HandleAsync(_connection, $"/tp \"{player2.Name}\"");

        Assert.Equal((int)(11 * Map.MAP_UNIT), _player.PositionX);
        Assert.Equal((int)(27 * Map.MAP_UNIT), _player.PositionY);
    }

    [Fact]
    public async Task CommandTeleportHereAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);
        world.Update(Tick()); // spawn entities
        player2.Move((int)(11 * Map.MAP_UNIT), (int)(27 * Map.MAP_UNIT));


        Assert.Equal((int)(11 * Map.MAP_UNIT), player2.PositionX);
        Assert.Equal((int)(27 * Map.MAP_UNIT), player2.PositionY);

        await _commandManager.HandleAsync(_connection, $"/tphere \"{player2.Name}\"");

        player2.WarpTo.Should().Be(((int)(10 * Map.MAP_UNIT), (int)(26 * Map.MAP_UNIT)));
    }

    [Fact]
    public async Task DebugCommandAsync()
    {
        var item = new ItemInstance { ItemId = 1, Count = 1 };
        var wearSlot = _player.Inventory.EquipmentWindow.GetWearPosition(_itemManager, item.ItemId);

        await _player.SetItemAsync(item, WindowType.INVENTORY, (ushort)wearSlot);

        await _commandManager.HandleAsync(_connection, "debug_damage");
        // simple calculation just for this test
        var minAttack = _player.GetPoint(EPoint.MIN_ATTACK_DAMAGE);
        var maxAttack = _player.GetPoint(EPoint.MAX_ATTACK_DAMAGE);
        var sentMessages = (_connection as MockedGameConnection).SentMessages;

        sentMessages.Should().ContainEquivalentOf(new ChatOutcoming { Message = $"Weapon Damage: 10-16" }, Config);
        sentMessages.Should()
            .ContainEquivalentOf(new ChatOutcoming { Message = $"Attack Damage: {minAttack}-{maxAttack}" }, Config);
        return;

        EquivalencyOptions<ChatOutcoming> Config(EquivalencyOptions<ChatOutcoming> cfg) =>
            cfg.Including(x => x.Message);
    }

    [Fact]
    public async Task ExperienceSelfCommandAsync()
    {
        await _commandManager.HandleAsync(_connection, "/exp 500");

        _player.GetPoint(EPoint.EXPERIENCE).Should().Be(500);
    }

    [Fact]
    public async Task ExperienceOtherCommandAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);

        await _commandManager.HandleAsync(_connection, $"/exp 500 \"{player2.Name}\"");

        player2.GetPoint(EPoint.EXPERIENCE).Should().Be(500);
    }

    [Fact]
    public async Task GiveSelfItemCommandAsync()
    {
        await _commandManager.HandleAsync(_connection, "/give $self 1 10");

        _player.Inventory.Items.Should().NotBeEmpty();
        _player.Inventory.Items.Should().ContainEquivalentOf(new ItemInstance { ItemId = 1, Count = 10 },
            cfg => cfg.Including(x => x.ItemId).Including(x => x.Count));
    }

    [Fact]
    public async Task GiveOtherItemCommandAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);

        await _commandManager.HandleAsync(_connection, $"/give \"{player2.Name}\" 1 10");

        player2.Inventory.Items.Should().NotBeEmpty();
        player2.Inventory.Items.Should().ContainEquivalentOf(new ItemInstance { ItemId = 1, Count = 10 },
            cfg => cfg.Including(x => x.ItemId).Including(x => x.Count));
    }

    [Fact]
    public async Task GiveItemCommand_InvalidPlayerAsync()
    {
        await _commandManager.HandleAsync(_connection, "/give missing 1 10");

        ((MockedGameConnection)_connection).SentMessages.Should()
            .ContainEquivalentOf(new ChatOutcoming { Message = "Target not found" },
                cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task GoldCommand_SelfAsync()
    {
        _player.GetPoint(EPoint.GOLD).Should().Be(0);
        await _commandManager.HandleAsync(_connection, "/gold 10");

        _player.GetPoint(EPoint.GOLD).Should().Be(10);
    }

    [Fact]
    public async Task GoldCommand_OtherAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);

        player2.GetPoint(EPoint.GOLD).Should().Be(0);
        await _commandManager.HandleAsync(_connection, $"/gold 10 \"{player2.Name}\"");
        player2.GetPoint(EPoint.GOLD).Should().Be(10);
    }

    [Fact]
    public async Task DropGold_AboveIntMaxValue_RemovesGold()
    {
        _player.SetPoint(EPoint.GOLD, uint.MaxValue);

        await _player.DropGoldAsync(2_500_000_000u);

        _player.GetPoint(EPoint.GOLD).Should().Be(1_794_967_295u);
    }

    [Fact]
    public async Task PickupGold_AboveIntMaxValue_AddsGoldAsync()
    {
        var map = Substitute.For<IMap>();
        _player.Map = map;
        _player.SetPoint(EPoint.GOLD, 10);
        var groundItem = Substitute.For<IGroundItem>();
        groundItem.Item.Returns(new ItemInstance { ItemId = 1 });
        groundItem.Amount.Returns(2_500_000_000u);
        groundItem.TryClaim().Returns(true);
        groundItem.PositionX.Returns(_player.PositionX);
        groundItem.PositionY.Returns(_player.PositionY);

        await _player.PickupAsync(groundItem);

        _player.GetPoint(EPoint.GOLD).Should().Be(2_500_000_010u);
        map.Received(1).DespawnEntity(groundItem);
    }

    [Fact]
    public async Task GotoCommand_CoordsAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities

        _player.Move((int)(Map.MAP_UNIT * 10), (int)(Map.MAP_UNIT * 26));

        Assert.Equal((int)(10 * Map.MAP_UNIT), _player.PositionX);
        Assert.Equal((int)(26 * Map.MAP_UNIT), _player.PositionY);

        await _commandManager.HandleAsync(_connection, "/goto 11 27");

        Assert.Equal((int)(_player.Map.Position.X + 11 * 100), _player.PositionX);
        Assert.Equal((int)(_player.Map.Position.Y + 27 * 100), _player.PositionY);
    }

    [Fact]
    public async Task CommandTeleportHere_WithTheTickRunning_WarpsOnTheTickAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);
        world.Update(Tick()); // spawn entities
        player2.Move((int)(11 * Map.MAP_UNIT), (int)(27 * Map.MAP_UNIT));
        var simulation = _services.GetRequiredService<SimulationThread>();
        var tick = new Thread(simulation.Enter); // S1-60: a tick runs on another thread
        tick.Start();
        tick.Join();
        try
        {
            await _commandManager.HandleAsync(_connection, $"/tphere \"{player2.Name}\"");

            player2.WarpTo.Should().BeNull("the GM's thread does not warp another player");
            var update = new Thread(() =>
            {
                simulation.Enter(); // the tick's own thread runs it
                world.Update(Tick());
            });
            update.Start();
            update.Join();
            player2.WarpTo.Should().Be(((int)(10 * Map.MAP_UNIT), (int)(26 * Map.MAP_UNIT)));
        }
        finally
        {
            simulation.Exit();
        }
    }

    [Fact]
    public async Task GotoCommand_WithTheTickRunning_PlacesThePlayerOnTheTickAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities
        _player.Move((int)(Map.MAP_UNIT * 10), (int)(Map.MAP_UNIT * 26));
        var simulation = _services.GetRequiredService<SimulationThread>();
        var tick = new Thread(simulation.Enter); // S1-60: a tick runs on another thread
        tick.Start();
        tick.Join();
        try
        {
            await _commandManager.HandleAsync(_connection, "/goto 11 27");

            _player.PositionX.Should().Be((int)(10 * Map.MAP_UNIT), "only the tick moves the player");
            var update = new Thread(() =>
            {
                simulation.Enter(); // the tick's own thread runs it: off it, the placement asserts (debug)
                world.Update(Tick());
            });
            update.Start();
            update.Join();
            _player.PositionX.Should().Be((int)(_player.Map!.Position.X + 11 * 100));
            _player.PositionY.Should().Be((int)(_player.Map.Position.Y + 27 * 100));
        }
        finally
        {
            simulation.Exit();
        }
    }

    [Fact]
    public async Task AMoveRefusedOnTheTick_ClosesTheConnectionOffTheTickAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities
        var simulation = _services.GetRequiredService<SimulationThread>();
        // the tick on a thread of its own, as in production (GameServer.RunTicks). The test's own thread comes from
        // the pool, and the Close queued there could then run on that same thread: the ids matched (CI of #140)
        using var closeSeen = new ManualResetEventSlim();
        var tickThread = 0;
        var tick = new Thread(() =>
        {
            tickThread = Environment.CurrentManagedThreadId;
            simulation.Enter();
            try
            {
                // S1-60: Close runs the start of OnCloseAsync (Redis, despawn) where it is called: never the tick
                CharacterMoveHandler.Apply(_connection, new CharacterMove { MovementType = (CharacterMovementType)5 },
                    NullLogger.Instance);
            }
            finally
            {
                simulation.Exit();
            }

            closeSeen.Wait(TimeSpan.FromSeconds(10)); // alive meanwhile: no other thread can be given its id
        }) { IsBackground = true };
        tick.Start();

        int closedOn;
        try
        {
            closedOn = await ((MockedGameConnection)_connection).Closed.Task.WaitAsync(TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);
        }
        finally
        {
            // also when the Close never came: the thread must leave its Wait before the event is disposed
            closeSeen.Set();
            tick.Join(TimeSpan.FromSeconds(10)).Should().BeTrue();
        }

        closedOn.Should().NotBe(tickThread, "the tick hands the Close to the thread pool");
    }

    [Fact]
    public async Task GotoCommand_MovementCheckStartsAtTheNewPositionAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities
        var player = (PlayerEntity)_player;
        player.Move((int)(Map.MAP_UNIT * 10), (int)(Map.MAP_UNIT * 26));
        var (oldX, oldY) = (player.PositionX, player.PositionY);

        await _commandManager.HandleAsync(_connection, "/goto 11 27");

        // S1-05: the client reports positions around the new place; the old one is now too far
        var (x, y) = (player.PositionX, player.PositionY);
        player.AcceptClientPosition(x + 100, y).Should().BeTrue();
        player.AcceptClientPosition(oldX, oldY).Should().BeFalse();
        player.PositionX.Should().Be(x + 100);
    }

    [Fact]
    public async Task GotoCommand_MapAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities


        Assert.Equal((int)(10 * Map.MAP_UNIT), _player.PositionX);
        Assert.Equal((int)(26 * Map.MAP_UNIT), _player.PositionY);

        await _commandManager.HandleAsync(_connection, "/goto --map map_b2");

        // target position is half of X & Y
        Assert.Equal((int)(13 * Map.MAP_UNIT), _player.PositionX);
        Assert.Equal((int)(29 * Map.MAP_UNIT), _player.PositionY);
    }

    [Fact]
    public async Task HelpCommandAsync()
    {
        await _commandManager.HandleAsync(_connection, "/help");

        var messages = (_connection as MockedGameConnection).SentMessages;
        messages.Should().HaveCountGreaterThan(1);
        messages.Select(x => x.Message).Should().Contain(["- /stat_reset", "- /stat_reset_full", "- /stat-"]);
        messages[0].Should().BeEquivalentTo(
            new ChatOutcoming { Message = "The following commands are available", MessageType = ChatMessageType.INFO },
            cfg => cfg
                .Including(x => x.Message)
                .Using<string>(ctx => ctx.Subject.Should().StartWith(ctx.Expectation)).WhenTypeIs<string>()
        );
    }

    // S1-41: a normal player is shown only the commands it may use; an operator also sees the GM ones
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HelpCommand_ListsOnlyTheCommandsThePlayerMayUseAsync(bool gm)
    {
        if (!gm) _player.Groups.Clear(); // the test player is an operator

        await _commandManager.HandleAsync(_connection, "/help");

        var listed = ((MockedGameConnection)_connection).SentMessages.Skip(1).Select(x => x.Message).ToList();
        listed.Should().Contain(["- /quit", "- /logout", "- /restart_here"], "no permission needed");
        if (gm) listed.Should().Contain(["- /kick", "- /goto", "- /reload_perms"]);
        else listed.Should().NotContain(x => x == "- /kick" || x == "- /goto" || x == "- /reload_perms");
        listed.Should().OnlyContain(x => _commandManager.CanUseCommand(_player, x.Substring(3)));
    }

    [Fact]
    public async Task KickCommandAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);

        await _commandManager.HandleAsync(_connection, $"/kick \"{player2.Name}\"");

        Assert.Null(world.GetPlayer(player2.Name));
    }

    [Fact]
    public async Task KickCommand_InvalidAsync()
    {
        await _commandManager.HandleAsync(_connection, "/kick something");

        (_connection as MockedGameConnection).SentMessages.Should()
            .ContainEquivalentOf(new ChatOutcoming { Message = "Target not found" },
                cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task LevelCommand_SelfAsync()
    {
        _player.GetPoint(EPoint.LEVEL).Should().Be(1);

        await _commandManager.HandleAsync(_connection, "/level 30");

        _player.GetPoint(EPoint.LEVEL).Should().Be(30);
    }

    [Fact]
    public async Task LevelCommand_OtherAsync()
    {
        var world = await PrepareWorldAsync();
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        world.SpawnEntity(_player);
        world.SpawnEntity(player2);

        player2.GetPoint(EPoint.LEVEL).Should().Be(1);

        await _commandManager.HandleAsync(_connection, $"/level 30 \"{player2.Name}\"");

        player2.GetPoint(EPoint.LEVEL).Should().Be(30);
    }

    [Fact]
    public async Task LogoutCommandAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);

        world.GetPlayer(_player.Name).Should().NotBeNull();

        _player.Player.PlayTime = 0;
        _timeProvider.Advance(TimeSpan.FromMinutes(1));

        await _commandManager.HandleAsync(_connection, "/logout");

        _player.GetPoint(EPoint.PLAY_TIME).Should().Be(1);
        world.GetPlayer(_player.Name).Should().BeNull();
    }

    /// <summary>The time played raises the alignment at the save: 5 a minute, 60 when it is negative</summary>
    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1000, -880)]
    public async Task Tick_RaisesTheAlignmentByTheWholeMinutes_AndTheLogoutAddsNothing(int start, int expected)
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // the minute starts on the first tick
        _player.AddAlignment(start - _player.Alignment);

        world.Update(Tick(90_000)); // one whole minute, half a minute carried
        world.Update(Tick(30_000)); // the carried half completes the second
        await _commandManager.HandleAsync(_connection, "/logout");

        _player.Alignment.Should().Be(expected);
    }

    [Theory]
    [InlineData("-15000", -15000)]
    [InlineData("250000", 200000)] // within the limits
    [InlineData("-999999", -200000)]
    [InlineData("-15000", -15000, "alignment")]
    public async Task SetCommand_Align_SetsTheInternalValue(string value, int expected, string field = "align")
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // on the map: the command finds its target there

        await _commandManager.HandleAsync(_connection, $"/set \"{_player.Name}\" {field} {value}");

        _player.Alignment.Should().Be(expected);
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("4294967296")] // past uint
    public async Task SetCommand_Gold_RefusesAValueOutOfRange(string value)
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick());
        _player.SetPoint(EPoint.GOLD, 100);

        await _commandManager.HandleAsync(_connection, $"/set \"{_player.Name}\" gold {value}");

        _player.GetPoint(EPoint.GOLD).Should().Be(100);
    }

    [Fact]
    public async Task SetCommand_Gold_PastLong_IsAParseError()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick());
        _player.SetPoint(EPoint.GOLD, 100);

        var act = () => _commandManager.HandleAsync(_connection, $"/set \"{_player.Name}\" gold 99999999999999999999");

        await act.Should().ThrowAsync<CommandValidationException>();
        _player.GetPoint(EPoint.GOLD).Should().Be(100);
    }

    [Fact]
    public async Task PhaseSelectCommandAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);

        world.GetPlayer(_player.Name).Should().NotBeNull();
        (_connection as MockedGameConnection).SentPhases.Should()
            .NotContainEquivalentOf(new GcPhase { Phase = EPhase.SELECT });

        _player.Player.PlayTime = 0;
        _timeProvider.Advance(TimeSpan.FromMinutes(1));

        await _commandManager.HandleAsync(_connection, "/phase_select");

        _player.GetPoint(EPoint.PLAY_TIME).Should().Be(1);
        _player.Connection.Phase.Should().Be(EPhase.SELECT);
        (_connection as MockedGameConnection).SentPhases.Should()
            .ContainEquivalentOf(new GcPhase { Phase = EPhase.SELECT });
        world.GetPlayer(_player.Name).Should().BeNull();
    }

    [Fact]
    public async Task QuitCommandAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);

        world.GetPlayer(_player.Name).Should().NotBeNull();

        await _commandManager.HandleAsync(_connection, "/quit");

        world.GetPlayer(_player.Name).Should().BeNull();
    }

    [Fact]
    public async Task RestartHereCommandAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);

        // level 1 warrior, HT 1, IQ 1: 600 + 40 HP, 200 + 20 SP (no level draws yet)
        _player.Health.Should().Be(640L);
        _player.Mana.Should().Be(220L);
        _player.PositionX.Should().Be(256000);
        _player.PositionY.Should().Be(665600);
        _player.Die();

        await _commandManager.HandleAsync(_connection, "/restart_here");

        _player.Health.Should().Be(PlayerConstants.RESPAWN_HEALTH);
        _player.Mana.Should().Be(PlayerConstants.RESPAWN_MANA);
        _player.PositionX.Should().Be(256000);
        _player.PositionY.Should().Be(665600);
    }

    [Fact]
    public async Task RestartTownCommandAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick(0.1));
        _player.Map.Should().NotBeNull();

        // level 1 warrior, HT 1, IQ 1: 600 + 40 HP, 200 + 20 SP (no level draws yet)
        _player.Health.Should().Be(640L);
        _player.Mana.Should().Be(220L);
        _player.PositionX.Should().Be(256000);
        _player.PositionY.Should().Be(665600);
        _player.Die();

        await _commandManager.HandleAsync(_connection, "/restart_town");

        _player.Health.Should().Be(PlayerConstants.RESPAWN_HEALTH);
        _player.Mana.Should().Be(PlayerConstants.RESPAWN_MANA);

        _player.PositionX.Should().Be((int)(_player.Map.Position.X + 675 * Map.SPAWN_POSITION_MULTIPLIER));
        _player.PositionY.Should().Be((int)(_player.Map.Position.Y + 1413 * Map.SPAWN_POSITION_MULTIPLIER));
    }

    [Fact]
    public async Task SpawnCommand_WithoutCountAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities
        _player.Move((int)(Map.MAP_UNIT * 13), (int)(Map.MAP_UNIT * 29)); // center of the map
        _player.Map.Entities.Count.Should().Be(1);

        await _commandManager.HandleAsync(_connection, "/spawn 101");
        world.Update(Tick()); // spawn entities

        _player.Map.Entities.Count.Should().Be(2);
    }

    [Fact]
    public async Task SpawnCommand_WithCountAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities
        _player.Move((int)(Map.MAP_UNIT * 13), (int)(Map.MAP_UNIT * 29)); // center of the map
        _player.Map.Entities.Count.Should().Be(1);

        await _commandManager.HandleAsync(_connection, "/spawn 101 10");
        world.Update(Tick()); // spawn entities

        _player.Map.Entities.Count.Should().Be(11);
    }

    [Fact]
    public async Task StatCommandAsync()
    {
        _player.AddPoint(EPoint.STATUS_POINTS, 1);
        _player.GetPoint(EPoint.HT).Should().Be(1);

        await _commandManager.HandleAsync(_connection, "/stat ht");

        _player.GetPoint(EPoint.HT).Should().Be(2);
    }

    [Theory]
    [InlineData("MOVE_SPEED", EPoint.MOVE_SPEED)]
    [InlineData("CRITICAL_PERCENTAGE", EPoint.CRITICAL_PERCENTAGE)]
    [InlineData("LEVEL", EPoint.LEVEL)]
    public async Task StatCommand_OnlyAcceptsBaseStatsAsync(string pointName, EPoint point)
    {
        // Like the original server: /stat takes st/ht/dx/iq only, never an arbitrary EPoint
        _player.AddPoint(EPoint.STATUS_POINTS, 1);
        var before = _player.GetPoint(point);
        var statusPointsBefore = _player.GetPoint(EPoint.STATUS_POINTS);

        await _commandManager.HandleAsync(_connection, $"/stat {pointName}");

        _player.GetPoint(point).Should().Be(before);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(statusPointsBefore);
    }

    [Fact]
    public async Task StatCommand_WithStatusPointsAboveIntMaxAsync()
    {
        // Regression: the command cast the uint point value to int, so this became negative and was ignored
        _player.Player.AvailableStatusPoints = (uint)int.MaxValue + 1;
        _player.GetPoint(EPoint.HT).Should().Be(1);

        await _commandManager.HandleAsync(_connection, "/stat ht");

        _player.GetPoint(EPoint.HT).Should().Be(2);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be((uint)int.MaxValue);
    }

    // S2-06: like the original, any count at once (no limit of 10), only the points left
    [Fact]
    public async Task StatVal_MoreThanTenAtOnceAsync()
    {
        _player.Player.AvailableStatusPoints = 30;

        await _commandManager.HandleAsync(_connection, "/stat_val ht 25");
        await _commandManager.HandleAsync(_connection, "/stat_val st 40");

        _player.GetPoint(EPoint.HT).Should().Be(26);
        _player.GetPoint(EPoint.ST).Should().Be(6, "only 5 points were left");
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(0);
    }

    // S2-06: the original's MAX_STAT is 90 (it was 99 here)
    [Fact]
    public async Task StatVal_StopsAtNinetyAsync()
    {
        _player.Player.AvailableStatusPoints = 20;
        _player.Player.Ht = 85;

        await _commandManager.HandleAsync(_connection, "/stat_val ht 10");
        await _commandManager.HandleAsync(_connection, "/stat ht");

        _player.GetPoint(EPoint.HT).Should().Be(90);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(15, "only the 5 points up to 90 are used");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    public async Task StatVal_ZeroOrLess_DoesNothingAsync(string count)
    {
        _player.Player.AvailableStatusPoints = 5;

        await _commandManager.HandleAsync(_connection, $"/stat_val ht {count}");

        _player.GetPoint(EPoint.HT).Should().Be(1);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(5);
    }

    // S2-06: like the original, no status point moves while transformed (polymorph), with a message
    [Theory]
    [InlineData("/stat ht")]
    [InlineData("/stat_val ht 5")]
    [InlineData("/stat- ht")]
    public async Task StatCommands_Polymorphed_AreRefusedAsync(string command)
    {
        _player.Player.AvailableStatusPoints = 5;
        _player.Player.StatResetCount = 1;
        _player.Player.Ht = 10;
        ((PlayerEntity)_player).AddAffect(PlayerEntity.AFFECT_POLYMORPH, EApplyType.NONE, 0, 0, 10, 0, evenIfZero: true);

        await _commandManager.HandleAsync(_connection, command);

        _player.GetPoint(EPoint.HT).Should().Be(10);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(5);
        _player.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(1);
        ((MockedGameConnection)_connection).SentMessages.Should()
            .Contain(m => m.Message == StatValCommand.PolymorphedMessage);
    }

    // S2-06: /stat- gives the point back and uses one reset; HT takes the max HP down with it
    [Fact]
    public async Task StatMinus_GivesThePointBackAndUsesOneResetAsync()
    {
        _player.Player.StatResetCount = 2;
        _player.Player.AvailableStatusPoints = 0;
        _player.AddPoint(EPoint.HT, 4); // 5
        var maxHp = _player.Player.MaxHp;

        await _commandManager.HandleAsync(_connection, "/stat- ht");

        _player.GetPoint(EPoint.HT).Should().Be(4);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(1);
        _player.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(1);
        _player.Player.MaxHp.Should().BeLessThan(maxHp);
    }

    [Fact]
    public async Task StatMinus_WithoutResets_DoesNothingAsync()
    {
        _player.Player.StatResetCount = 0;
        _player.Player.AvailableStatusPoints = 0;
        _player.Player.St = 5;

        await _commandManager.HandleAsync(_connection, "/stat- st");

        _player.GetPoint(EPoint.ST).Should().Be(5);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(0);
    }

    // like the original: never below the job's start value
    [Fact]
    public async Task StatMinus_AtTheJobsStartValue_DoesNothingAsync()
    {
        var job = _services.GetRequiredService<IJobManager>().Get(_player.Player.PlayerClass)!;
        job.Dx = 5;
        _player.Player.StatResetCount = 1;
        _player.Player.AvailableStatusPoints = 0;
        _player.Player.Dx = 5;

        await _commandManager.HandleAsync(_connection, "/stat- dx");

        _player.GetPoint(EPoint.DX).Should().Be(5);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(0);
        _player.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(1);
    }

    [Fact]
    public async Task StatMinus_OnlyTheBaseStatsAsync()
    {
        _player.Player.StatResetCount = 1;
        _player.Player.AvailableStatusPoints = 0;

        await _commandManager.HandleAsync(_connection, "/stat- level");

        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(0);
        _player.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(1);
    }

    private async Task<IWorld> PrepareWorldAsync()
    {
        if (!Directory.Exists("data")) Directory.CreateDirectory("data");
        await Task.WhenAll(_services.GetServices<ILoadable>().Select(x => x.LoadAsync()));
        var world = _services.GetRequiredService<IWorld>();
        await world.LoadAsync();
        await world.InitAsync();
        return world;
    }

    [Fact]
    public async Task ReloadPermissionsCommand_WithoutTargetAsync()
    {
        // Prepare
        var updatedGroup = Guid.NewGuid();
        var groupName = "test";

        var newPermissions = new[] { "reload_perms", "goto" };
        var cacheManager = _services.GetRequiredService<ICacheManager>();
        var commandRepo = _services.GetRequiredService<ICommandPermissionRepository>();
        commandRepo.GetPermissionsForGroupAsync(Arg.Any<Guid>()).Returns(newPermissions);
        commandRepo.GetGroupsAsync().Returns([
            new PermissionGroup { Id = updatedGroup, Name = groupName, Permissions = newPermissions }
        ]);

        cacheManager.CreateList<Guid>(Arg.Any<string>())
            .RangeAsync(0, 0).Returns([updatedGroup]);

        // Act
        await _commandManager.HandleAsync(_connection, "/reload_perms");

        // Assert
        _commandManager.Groups.Keys.Should().Contain(updatedGroup);
        _commandManager.Groups.Values.Should().ContainEquivalentOf(new PermissionGroup
        {
            Id = updatedGroup, Name = groupName, Permissions = newPermissions
        });

        await _commandManager.ReloadAsync(TestContext.Current.CancellationToken);

        await _player.ReloadPermissionsAsync();

        ((MockedGameConnection)_connection).SentMessages.Should().ContainEquivalentOf(
            new ChatOutcoming { Message = "Permissions reloaded" }, cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task ReloadPermissionsCommand_NormalPlayer_IsRefusedWithoutDatabaseQueriesAsync()
    {
        // SEC-40: a player without groups spams /reload_perms
        _player.Groups.Clear();
        var commandRepo = _services.GetRequiredService<ICommandPermissionRepository>();
        commandRepo.ClearReceivedCalls();
        var cacheManager = _services.GetRequiredService<ICacheManager>();
        cacheManager.ClearReceivedCalls();

        for (var i = 0; i < 50; i++)
        {
            await _commandManager.HandleAsync(_connection, "/reload_perms");
        }

        await commandRepo.DidNotReceive().GetGroupsAsync();
        await commandRepo.DidNotReceive().GetGroupsForPlayerAsync(Arg.Any<uint>());
        await cacheManager.DidNotReceive().KeysAsync(Arg.Any<string>());
        var messages = ((MockedGameConnection)_connection).SentMessages.Select(x => x.Message).ToList();
        messages.Should().HaveCount(50).And.OnlyContain(x => x == "You don't have enough permission to use this command");
    }

    [Fact]
    public async Task MakeGuildCommand_NormalPlayer_IsRefusedAsync()
    {
        // GM command in the original (GM_HIGH_WIZARD); players create guilds through the NPC
        _commandManager.Register("QuantumCore.Game.Commands.Guild", typeof(SpawnCommand).Assembly);
        _player.Groups.Clear();

        await _commandManager.HandleAsync(_connection, "/makeguild Test");

        ((MockedGameConnection)_connection).SentMessages.Should().ContainSingle(x =>
            x.Message == "You don't have enough permission to use this command");
    }

    [Fact]
    public async Task InGameShopCommandAsync()
    {
        // Prepare
        _services.GetRequiredService<IOptions<GameOptions>>().Value.InGameShop = "test";

        // Act
        await _commandManager.HandleAsync(_connection, "/in_game_mall");

        // Assert
        ((MockedGameConnection)_connection).SentMessages.Should().ContainEquivalentOf(
            new ChatOutcoming { Message = "mall test", MessageType = ChatMessageType.COMMAND },
            cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task UserCommandAsync()
    {
        _gameServer.Connections.Returns([_connection]);

        await _commandManager.HandleAsync(_connection, "/user");

        ((MockedGameConnection)_connection).SentMessages.Should().ContainEquivalentOf(
            new ChatOutcoming
            {
                Message = $"Lv{_player.GetPoint(EPoint.LEVEL)} {_player.Name}", MessageType = ChatMessageType.INFO
            }, cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task AdvanceCommand_NoLevelAsync()
    {
        _player.SetPoint(EPoint.LEVEL, 1);

        await _commandManager.HandleAsync(_connection, $"/a $self");

        _player.GetPoint(EPoint.LEVEL).Should().Be(2);

        ((MockedGameConnection)_connection).SentMessages.Should().ContainEquivalentOf(
            new ChatOutcoming { Message = "You have advanced to level 2" }, cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task AdvanceCommand_LevelSpecifiedAsync()
    {
        _player.SetPoint(EPoint.LEVEL, 1);

        await _commandManager.HandleAsync(_connection, $"/a $self 10");

        _player.GetPoint(EPoint.LEVEL).Should().Be(11);

        ((MockedGameConnection)_connection).SentMessages.Should().ContainEquivalentOf(
            new ChatOutcoming { Message = "You have advanced to level 11" }, cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task AdvanceCommand_OtherTargetAsync()
    {
        using var player2 = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, _playerDataFaker.Generate());
        player2.SetPoint(EPoint.LEVEL, 1);

        var world = await PrepareWorldAsync();
        world.SpawnEntity(player2);

        await _commandManager.HandleAsync(_connection, $"/a {player2.Player.Name} 4");

        player2.GetPoint(EPoint.LEVEL).Should().Be(5);

        ((MockedGameConnection)_connection).SentMessages.Should().ContainEquivalentOf(
            new ChatOutcoming { Message = "You have advanced to level 5" }, cfg => cfg.Including(x => x.Message));
    }

    [Fact]
    public async Task LoadAsync_NewCharacterWithoutSkillGroupAsync()
    {
        // found by the headless client (S0-04): selecting a freshly created character threw
        // IndexOutOfRangeException in AssignDefaultActiveSkills and closed the connection
        var data = _playerDataFaker.Generate();
        data.SkillGroup = ESkillGroup.UNKNOWN;
        using var player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services, data);

        await player.LoadAsync();

        player.Player.SkillGroup.Should().Be(ESkillGroup.UNKNOWN);
    }

    [Fact]
    public async Task SetJobCommand_ValidLevelAsync()
    {
        // Prepare
        _player.Player.SkillGroup = 0;
        _player.Player.PlayerClass = 0;
        _player.SetPoint(EPoint.LEVEL, 5);

        // Act
        await _commandManager.HandleAsync(_connection, "/setjob 1");

        // Assert
        _player.Player.SkillGroup.Should().Be(ESkillGroup.BRANCH_A);
        ((MockedGameConnection)_connection).SentPackets.Should()
            .ContainEquivalentOf(new ChangeSkillGroup { SkillGroup = ESkillGroup.BRANCH_A });
    }

    // A tab splits the arguments as a space does (the command line splits on char.IsWhiteSpace): the chat's clean
    // makes it a space, it does not remove it ("/setjob1")
    [Theory]
    [InlineData("/setjob 1")]
    [InlineData("/setjob\t1")]
    [InlineData("/setjob\r\n1")]
    public async Task SetJobCommand_FromTheChat_TabOrLineBreakSplitsAsASpaceAsync(string line)
    {
        _player.Player.SkillGroup = 0;
        _player.Player.PlayerClass = 0;
        _player.SetPoint(EPoint.LEVEL, 5);
        var chat = ActivatorUtilities.CreateInstance<QuantumCore.Game.PacketHandlers.Game.ChatIncomingHandler>(_services);

        await chat.ExecuteAsync(new GamePacketContext<ChatIncoming>
        {
            Connection = _connection, Packet = new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = line }
        }, TestContext.Current.CancellationToken);

        _player.Player.SkillGroup.Should().Be(ESkillGroup.BRANCH_A);
    }

    [Fact]
    public async Task SetJobCommand_InvalidLevelAsync()
    {
        // Prepare
        _player.Player.SkillGroup = 0;
        _player.SetPoint(EPoint.LEVEL, 3);

        // Act
        await _commandManager.HandleAsync(_connection, "/setjob 1");

        // Assert
        _player.Player.SkillGroup.Should().Be(0);
        ((MockedGameConnection)_connection).SentPackets.Should()
            .NotContainEquivalentOf(new ChangeSkillGroup { SkillGroup = ESkillGroup.BRANCH_A });
    }

    [Fact]
    public async Task SetJobCommand_InvalidJobAsync()
    {
        // Prepare
        _player.Player.SkillGroup = 0;
        _player.SetPoint(EPoint.LEVEL, 5);

        // Act
        await _commandManager.HandleAsync(_connection, "/setjob 4");

        // Assert
        _player.Player.SkillGroup.Should().Be(0);
        ((MockedGameConnection)_connection).SentPackets.Should()
            .NotContainEquivalentOf(new ChangeSkillGroup { SkillGroup = (ESkillGroup)4 });
    }

    [Fact]
    public async Task SkillUpCommand_ValidSkillAsync()
    {
        // Prepare
        _player.SetPoint(EPoint.LEVEL, 5);
        _player.Player.PlayerClass = 0;

        var skillId = ESkill.AURA_OF_THE_SWORD;

        _skillManager.GetSkill(skillId).Returns(new SkillData
        {
            Id = skillId, Type = (ESkillCategoryType)(_player.Player.PlayerClass + 1), Flags = ESkillFlags.ATTACK
        });
        _player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);

        // Act
        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)skillId}");

        // Assert
        var skill = _player.Skills[skillId];
        skill.Should().NotBeNull();
        skill.Level.Should().Be(ESkillLevel.NORMAL01);
    }

    [Fact]
    public async Task SkillUpCommand_CharacterWithoutSkillGroupAsync()
    {
        // CanUse indexed SkillList with SkillGroup - 1 = -1 and threw IndexOutOfRangeException
        _player.SetPoint(EPoint.LEVEL, 5);
        _player.Player.PlayerClass = 0;
        _player.Player.SkillGroup = ESkillGroup.UNKNOWN;
        const ESkill SKILL_ID = ESkill.AURA_OF_THE_SWORD;

        _player.Skills.CanUse(SKILL_ID).Should().BeFalse();

        // the command manager catches the exception and answers with this chat line, so check it is not sent
        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)SKILL_ID}");
        ((MockedGameConnection)_connection).SentMessages.Should()
            .NotContain(x => x.Message.StartsWith("Failed to execute command"));
    }

    // Leadership (vnum 121), a passive skill outside the skill groups
    private void PrepareLeadership(ESkillGroup skillGroup)
    {
        _skillManager.GetSkill(ESkill.LEADERSHIP).Returns(new SkillData
        {
            Id = ESkill.LEADERSHIP, Type = ESkillCategoryType.PASSIVE_SKILLS, MaxLevel = 40
        });
        _player.SetPoint(EPoint.LEVEL, 10);
        _player.Player.PlayerClass = 0;
        if (skillGroup == ESkillGroup.UNKNOWN) _player.Player.SkillGroup = ESkillGroup.UNKNOWN;
        else _player.Skills.SetSkillGroup(skillGroup);
    }

    private ESkillLevel LeadershipLevel => _player.Skills[ESkill.LEADERSHIP]?.Level ?? ESkillLevel.UNLEARNED;

    [Fact]
    public async Task SkillUpCommand_PassiveWithoutSkillGroup_DoesNotGoUpAsync()
    {
        // the original's SkillLevelUp returns before anything goes up while the skill group is 0
        PrepareLeadership(ESkillGroup.UNKNOWN);

        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)ESkill.LEADERSHIP}");

        LeadershipLevel.Should().Be(ESkillLevel.UNLEARNED);
    }

    [Fact]
    public async Task SkillUpCommand_PassiveWithSkillGroup_GoesUpAsync()
    {
        PrepareLeadership(ESkillGroup.BRANCH_B);

        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)ESkill.LEADERSHIP}");

        LeadershipLevel.Should().Be(ESkillLevel.NORMAL01);
    }

    [Fact]
    public void LearnSkillByBook_WithoutSkillGroup_IsRefusedBeforeCostingExperience()
    {
        PrepareLeadership(ESkillGroup.UNKNOWN);
        _player.Player.Experience = 30000;

        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeFalse();

        _player.Player.Experience.Should().Be(30000);
        LeadershipLevel.Should().Be(ESkillLevel.UNLEARNED);
    }

    [Fact]
    public async Task SkillUp_SkillOfTheOtherGroup_DoesNotGoUpAsync()
    {
        // warrior in group A (body); Shockwave is the first skill of group B (mental)
        _skillManager.GetSkill(ESkill.SHOCKWAVE).Returns(new SkillData
        {
            Id = ESkill.SHOCKWAVE, Type = ESkillCategoryType.WARRIOR_SKILLS, Flags = ESkillFlags.ATTACK
        });
        _player.SetPoint(EPoint.LEVEL, 5);
        _player.Player.PlayerClass = 0;
        _player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);

        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)ESkill.SHOCKWAVE}");
        _player.Skills.SkillUp(ESkill.SHOCKWAVE);

        (_player.Skills[ESkill.SHOCKWAVE]?.Level ?? ESkillLevel.UNLEARNED).Should().Be(ESkillLevel.UNLEARNED);
    }

    [Theory]
    [InlineData(ESkillGroup.UNKNOWN, ESkillLevel.UNLEARNED)]
    [InlineData(ESkillGroup.BRANCH_A, ESkillLevel.NORMAL01)]
    public void SkillUp_HorseSkillByQuest_OnlyWithSkillGroup(ESkillGroup skillGroup, ESkillLevel expected)
    {
        // horse skills (type 5) skip the group in the original's IsLearnableSkill, but SkillLevelUp still needs one;
        // by quest, so no horse skill point is needed
        _skillManager.GetSkill(ESkill.HORSE_CHARGE).Returns(new SkillData
        {
            Id = ESkill.HORSE_CHARGE, Type = ESkillCategoryType.HORSE_SKILLS, Flags = ESkillFlags.ATTACK
        });
        _player.SetPoint(EPoint.LEVEL, 10);
        _player.Player.PlayerClass = 0;
        if (skillGroup == ESkillGroup.UNKNOWN) _player.Player.SkillGroup = ESkillGroup.UNKNOWN;
        else _player.Skills.SetSkillGroup(skillGroup);

        _player.Skills.SkillUp(ESkill.HORSE_CHARGE, ESkillLevelMethod.QUEST);

        (_player.Skills[ESkill.HORSE_CHARGE]?.Level ?? ESkillLevel.UNLEARNED).Should().Be(expected);
    }

    [Theory]
    [InlineData(65, false)]
    [InlineData(66, true)]
    public void LearnSkillByBook_ReadsAboveSixtyFive_AndAlwaysCostsTheExperience(int roll, bool lucky)
    {
        // the original: number(1, 100) > 65, 35 %; 20 000 experience whatever the roll
        PrepareLeadership(ESkillGroup.BRANCH_A);
        _player.Player.Experience = 30000;
        ((PlayerEntity)_player).Random = new FixedRandom((_, _) => roll);

        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue();

        _player.Player.Experience.Should().Be(10000);
        LeadershipLevel.Should().Be(lucky ? ESkillLevel.NORMAL01 : ESkillLevel.UNLEARNED,
            "below M1 every read that succeeds levels up");
        var failed = ((MockedGameConnection)_connection).SentMessages.OfType<ChatOutcoming>()
            .Any(m => m.Message == "Failed to read the skill book.");
        failed.Should().Be(!lucky);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LearnSkillByBook_PassiveAtG1_NeedsElevenReads(bool savedWithZero)
    {
        // the original: read_count >= level - 20 for every level of a passive, so G1 (30) takes 11 successful reads
        PrepareLeadership(ESkillGroup.BRANCH_A);
        _player.Player.Experience = 30000; // the first read creates the skill
        ((PlayerEntity)_player).Random = new FixedRandom((_, _) => 66);
        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue();
        _player.Skills.SetLevel(ESkill.LEADERSHIP, ESkillLevel.GRAND_MASTER_G1);
        if (savedWithZero) ((QuantumCore.API.Game.Skills.Skill)_player.Skills[ESkill.LEADERSHIP]!).ReadsRequired = 0; // a save from before the fix
        _player.Player.Experience = 11 * 20000;

        for (var read = 1; read <= 10; read++)
        {
            _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue();
            LeadershipLevel.Should().Be(ESkillLevel.GRAND_MASTER_G1, $"read {read} of 11");
        }

        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue();
        LeadershipLevel.Should().Be(ESkillLevel.GRAND_MASTER_G2);
    }

    // the original's book affects (affect.h): given by the USE_AFFECT items 71094 and 71001, a marker of value 0
    private void GiveBookAffect(uint type) =>
        ((PlayerEntity)_player).AddAffect(type, EApplyType.NONE, 0, 0, 536870911, 0, evenIfZero: true);

    private bool HasBookAffect(uint type) => ((PlayerEntity)_player).HasAffect(type);

    // The original's LearnSkillByBook: number(1, 100) > 65, or > 0 with AFFECT_SKILL_BOOK_BONUS, which the read uses
    // up. With it a read cannot fail, so it is used up by a read that succeeds; a read refused before (no
    // experience) keeps it (below).
    [Theory]
    [InlineData(1, false, false)]
    [InlineData(65, false, false)]
    [InlineData(66, false, true)]
    [InlineData(1, true, true)]
    public void LearnSkillByBook_TheBookBonus_ReadsWithAnyRoll_AndIsUsedUp(int roll, bool bonus, bool reads)
    {
        PrepareLeadership(ESkillGroup.BRANCH_A);
        _player.Player.Experience = 30000;
        ((PlayerEntity)_player).Random = new FixedRandom((_, _) => roll);
        if (bonus) GiveBookAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS);

        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue();

        LeadershipLevel.Should().Be(reads ? ESkillLevel.NORMAL01 : ESkillLevel.UNLEARNED);
        HasBookAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeFalse("a read uses the bonus up");
    }

    [Fact]
    public void LearnSkillByBook_RefusedBeforeTheRead_KeepsTheBookBonus()
    {
        PrepareLeadership(ESkillGroup.BRANCH_A);
        _player.Player.Experience = 100; // under the 20 000 a read costs
        GiveBookAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS);

        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeFalse();

        HasBookAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
    }

    // The wait between reads (64 800 to 108 000 s, set by the server) refuses the book; AFFECT_SKILL_NO_BOOK_DELAY
    // skips it once and is used up by that read, as in the original
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LearnSkillByBook_DuringTheWait_IsRefused_UnlessNoBookDelay(bool noDelay)
    {
        PrepareLeadership(ESkillGroup.BRANCH_A);
        _player.Player.Experience = 30000;
        ((PlayerEntity)_player).Random = new FixedRandom((_, _) => 66);
        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue(); // creates the skill
        _player.Skills.SetSkillNextReadTime(ESkill.LEADERSHIP,
            (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600);
        _player.Player.Experience = 30000;
        if (noDelay) GiveBookAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY);

        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().Be(noDelay);

        _player.Player.Experience.Should().Be(noDelay ? 10000u : 30000u);
        LeadershipLevel.Should().Be(noDelay ? ESkillLevel.NORMAL02 : ESkillLevel.NORMAL01);
        HasBookAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY).Should().BeFalse();
        ((MockedGameConnection)_connection).SentMessages.OfType<ChatOutcoming>()
            .Any(m => m.Message.StartsWith("You cannot read this skill book yet", StringComparison.Ordinal))
            .Should().Be(!noDelay);
    }

    // The check passed with NO_BOOK_DELAY, which is gone by the read (used up meanwhile): no read during the wait
    [Fact]
    public void ReadSkillBook_DuringTheWait_WithoutNoBookDelayAnyMore_DoesNotRead()
    {
        PrepareLeadership(ESkillGroup.BRANCH_A);
        _player.Player.Experience = 30000;
        ((PlayerEntity)_player).Random = new FixedRandom((_, _) => 66);
        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue(); // creates the skill
        _player.Skills.SetSkillNextReadTime(ESkill.LEADERSHIP, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600);
        _player.Player.Experience = 30000;
        GiveBookAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY);
        var skills = (PlayerSkills)_player.Skills;
        skills.CanLearnSkillByBook(ESkill.LEADERSHIP, out var skill).Should().BeTrue();
        ((PlayerEntity)_player).RemoveAffects(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY);

        skills.ReadSkillBook(ESkill.LEADERSHIP, skill!).Should().BeFalse();

        _player.Player.Experience.Should().Be(30000u);
        LeadershipLevel.Should().Be(ESkillLevel.NORMAL01);
    }

    [Fact]
    public void LearnSkillByBook_WithoutAWait_KeepsNoBookDelay()
    {
        PrepareLeadership(ESkillGroup.BRANCH_A);
        _player.Player.Experience = 30000;
        GiveBookAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY);

        _player.Skills.LearnSkillByBook(ESkill.LEADERSHIP).Should().BeTrue();

        HasBookAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY).Should().BeTrue("only a wait uses it up");
    }

    [Fact]
    public void LearnSkillByBook_ClassSkillWithoutSkillGroup_IsRefused()
    {
        _skillManager.GetSkill(ESkill.THREE_WAY_CUT).Returns(new SkillData
        {
            Id = ESkill.THREE_WAY_CUT, Type = ESkillCategoryType.WARRIOR_SKILLS, Flags = ESkillFlags.ATTACK
        });
        _player.SetPoint(EPoint.LEVEL, 5);
        _player.Player.PlayerClass = 0;
        _player.Player.SkillGroup = ESkillGroup.UNKNOWN;
        _player.Player.Experience = 30000;

        _player.Skills.LearnSkillByBook(ESkill.THREE_WAY_CUT).Should().BeFalse();

        _player.Player.Experience.Should().Be(30000);
    }

    // First skill of group A per job (warrior, ninja, sura, shaman)
    private static readonly ESkill[] FirstSkillOfJob =
        [ESkill.THREE_WAY_CUT, ESkill.AMBUSH, ESkill.FINGER_STRIKE, ESkill.FLYING_TALISMAN];

    [Theory]
    [InlineData(EPlayerClassGendered.WARRIOR_MALE)]
    [InlineData(EPlayerClassGendered.NINJA_FEMALE)]
    [InlineData(EPlayerClassGendered.SURA_MALE)]
    [InlineData(EPlayerClassGendered.SHAMAN_FEMALE)]
    [InlineData(EPlayerClassGendered.WARRIOR_FEMALE)]
    [InlineData(EPlayerClassGendered.NINJA_MALE)]
    [InlineData(EPlayerClassGendered.SURA_FEMALE)]
    [InlineData(EPlayerClassGendered.SHAMAN_MALE)]
    public async Task SkillUpCommand_EveryGenderedClassUsesAndRaisesOnlyItsOwnSkillsAsync(
        EPlayerClassGendered playerClass)
    {
        var job = (int)playerClass % 4; // 0..3 male/female, 4..7 the other gender, same job order
        var own = FirstSkillOfJob[job];
        var other = FirstSkillOfJob[(job + 1) % 4];
        foreach (var (skillId, skillJob) in new[] { (own, job), (other, (job + 1) % 4) })
        {
            _skillManager.GetSkill(skillId).Returns(new SkillData
            {
                Id = skillId, Type = (ESkillCategoryType)(skillJob + 1), Flags = ESkillFlags.ATTACK
            });
        }

        _player.SetPoint(EPoint.LEVEL, 5);
        _player.Player.PlayerClass = playerClass;
        _player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);

        _player.Skills.CanUse(own).Should().BeTrue();
        _player.Skills.CanUse(other).Should().BeFalse();

        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)own}");
        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)other}");

        _player.Skills[own]!.Level.Should().Be(ESkillLevel.NORMAL01);
        (_player.Skills[other]?.Level ?? ESkillLevel.UNLEARNED).Should().Be(ESkillLevel.UNLEARNED);
    }

    [Fact]
    public async Task SkillUpCommand_MasterSkillAsync()
    {
        // Prepare
        _player.SetPoint(EPoint.LEVEL, 5);
        _player.Player.PlayerClass = 0;
        const ESkill SKILL_ID = ESkill.AURA_OF_THE_SWORD;

        _skillManager.GetSkill(SKILL_ID).Returns(new SkillData
        {
            Id = SKILL_ID, Type = (ESkillCategoryType)(_player.Player.PlayerClass + 1), Flags = ESkillFlags.ATTACK
        });
        _player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);
        _player.Skills[SKILL_ID].Level = ESkillLevel.NORMAL19;
        _player.Skills[SKILL_ID].MasterType = ESkillMasterType.NORMAL;

        // Act
        await _commandManager.HandleAsync(_connection, $"/skillup {(uint)SKILL_ID}");

        // Assert
        var skill = _player.Skills[SKILL_ID];
        skill.Should().NotBeNull();
        skill.Level.Should().Be(ESkillLevel.MASTER_M1);
        skill.MasterType.Should().Be(ESkillMasterType.MASTER);
    }

    // Berserk (vnum 3) formulas from the original skill_proto; at M1 it costs 120 SP (validacao-ulthar-v2.md)
    private SkillData PrepareBerserk(ESkillLevel level = ESkillLevel.MASTER_M1,
        ESkillMasterType masterType = ESkillMasterType.MASTER)
    {
        _player.SetPoint(EPoint.LEVEL, 5);
        _player.Player.PlayerClass = 0;
        var proto = new SkillData
        {
            Id = ESkill.BERSERKER_FURY, Type = ESkillCategoryType.WARRIOR_SKILLS, MaxLevel = 1,
            Flags = ESkillFlags.SELF_ONLY, PointOnType = EApplyType.ATTACK_SPEED, PointPoly = "50*k",
            SpCostPoly = "50+140*k", DurationPoly = "60+90*k", CooldownPoly = "63+10*k"
        };
        _skillManager.GetSkill(ESkill.BERSERKER_FURY).Returns(proto);
        _player.Skills.SetSkillGroup(ESkillGroup.BRANCH_A);
        _player.Skills[ESkill.BERSERKER_FURY]!.Level = level;
        _player.Skills[ESkill.BERSERKER_FURY]!.MasterType = masterType;
        return proto;
    }

    private int AttackSpeedBonus => ((PlayerEntity)_player).GetAffectBonus(EApplyType.ATTACK_SPEED);

    [Fact]
    public void GetAffectBonus_FollowsAddReplaceRemoveAndClear()
    {
        // kept as a sum per apply type next to the list (RegenGetPointBenchmark): every change must reach it
        var player = (PlayerEntity)_player;
        player.AddAffect(1, EApplyType.STR, 5, 0, -1, 0, isPassive: true);
        player.AddAffect(2, EApplyType.STR, 3, 0, -1, 0);
        player.AddAffect(2, EApplyType.STR, 4, 0, -1, 0); // replaces the 3
        player.GetAffectBonus(EApplyType.STR).Should().Be(9);

        player.ClearPassiveAffects();
        player.GetAffectBonus(EApplyType.STR).Should().Be(4);

        player.AddAffect(3, EApplyType.STR, 2, 0, -1, 0);
        player.RemoveAffect(2, EApplyType.STR);
        player.GetAffectBonus(EApplyType.STR).Should().Be(2);

        player.ClearAffects();
        player.GetAffectBonus(EApplyType.STR).Should().Be(0);
    }

    // Like the original's m_afAffectFlag: the affects' flags, sent in CharacterUpdate (UpdatePacket) when they change,
    // on add and on end; the passive skills send nothing, and a replaced affect with the same flag only for its speed
    [Fact]
    public void AffectFlags_FollowTheAffects_AndAnUpdateGoesOnEachChange()
    {
        var player = (PlayerEntity)_player;
        var sent = ((MockedGameConnection)_connection).SentPackets;
        const uint potion = (uint)EAffectFlags.MOVEMENT_SPEED_POTION, berserk = (uint)EAffectFlags.JEONGWIHON;
        ulong[] Updates() => [.. sent.OfType<CharacterUpdate>().Select(x => x.Affects)];

        player.AddAffect(1, EApplyType.STR, 5, berserk, -1, 0, isPassive: true);
        player.AddAffect(200, EApplyType.MOV_SPEED, 20, potion, -1, 0);
        player.AddAffect(200, EApplyType.MOV_SPEED, 30, potion, -1, 0); // the same flag, a new speed
        player.AddAffect(94, EApplyType.STR, 10, berserk, -1, 0); // no speed: only the flag sends it
        player.AffectFlags.Should().Be(potion | berserk);

        player.RemoveAffect(200, EApplyType.MOV_SPEED);
        player.RemoveAffects(94);

        player.AffectFlags.Should().Be(0);
        Updates().Should().Equal(potion, potion, potion | berserk, berserk, 0UL);
    }

    // A speed potion changes the speed and the flag at once: one CharacterUpdate with both, as the original's single
    // UpdatePacket after the change (here two went, one for the speed and one for the flag); and one when it ends
    [Fact]
    public void SpeedPotion_OneUpdateWithTheSpeedAndTheFlag_OnAddAndOnEnd()
    {
        var player = (PlayerEntity)_player;
        var sent = ((MockedGameConnection)_connection).SentPackets;
        const uint potion = (uint)EAffectFlags.MOVEMENT_SPEED_POTION;
        var speed = player.MovementSpeed;

        player.AddAffect(200, EApplyType.MOV_SPEED, 20, potion, -1, 0);

        var add = sent.OfType<CharacterUpdate>().Should().ContainSingle().Subject;
        (add.Affects, add.MoveSpeed).Should().Be(((ulong)potion, player.MovementSpeed));
        player.MovementSpeed.Should().BeGreaterThan(speed);
        sent.Clear();

        player.RemoveAffect(200, EApplyType.MOV_SPEED);

        var end = sent.OfType<CharacterUpdate>().Should().ContainSingle().Subject;
        (end.Affects, end.MoveSpeed).Should().Be((0UL, speed));
    }

    private abstract record AffectOp;
    private sealed record AddOp(uint Type, EApplyType ApplyOn, int Value, int Duration, bool Sp, bool Passive) : AffectOp;
    private sealed record RemoveOneOp(uint Type, EApplyType ApplyOn) : AffectOp;
    private sealed record RemoveTypeOp(uint Type) : AffectOp;
    private sealed record AdvanceOp(int Seconds) : AffectOp;
    private sealed record SpOp(bool Empty) : AffectOp;
    private sealed record ClearPassiveOp : AffectOp;
    private sealed record ClearAllOp : AffectOp;

    private static readonly EApplyType[] AffectApplies = [EApplyType.STR, EApplyType.MAX_HP, EApplyType.ATTACK_SPEED];

    private static Gen<AffectOp> AffectOpGen
    {
        get
        {
            var type = Gen.UInt[1, 3];
            var applyOn = Gen.Int[0, AffectApplies.Length - 1].Select(i => AffectApplies[i]);
            return Gen.Frequency<AffectOp>(
                (6, Gen.Select(type, applyOn, Gen.Int[-5, 5], Gen.Int[0, 3], Gen.Bool, Gen.Bool,
                    (t, a, v, d, sp, passive) => (AffectOp)new AddOp(t, a, v, d, sp, passive))),
                (2, Gen.Select(type, applyOn, (t, a) => (AffectOp)new RemoveOneOp(t, a))),
                (2, type.Select(t => (AffectOp)new RemoveTypeOp(t))),
                (3, Gen.Int[1, 4].Select(n => (AffectOp)new AdvanceOp(n))),
                (1, Gen.Bool.Select(e => (AffectOp)new SpOp(e))),
                (1, Gen.Const<AffectOp>(new ClearPassiveOp())),
                (1, Gen.Const<AffectOp>(new ClearAllOp())));
        }
    }

    private sealed class ModelAffect(AddOp add)
    {
        public AddOp Add { get; } = add;
        public int SecondsLeft { get; set; } = add.Duration > 0 ? add.Duration : int.MaxValue;
    }

    [Fact]
    public void GetAffectBonus_MatchesAModelOfTheAffects()
    {
        // the cached sum per apply type against a model of the list: add/replace, both removes, the expiry and the
        // SP drain (events), and both clears. The SP is either plenty or none, so the model needs no drain order.
        var player = (PlayerEntity)_player;
        var events = _services.GetRequiredService<EventSystem>();
        AffectOpGen.Array[1, 30].Sample(ops =>
        {
            player.ClearAffects();
            player.Mana = 1_000_000;
            var model = new List<ModelAffect>();
            var hasSp = true;
            foreach (var op in ops)
            {
                switch (op)
                {
                    case AddOp add:
                        player.AddAffect(add.Type, add.ApplyOn, add.Value, 0, add.Duration, add.Sp ? 1 : 0,
                            add.Passive);
                        if (add.Value == 0) break;
                        model.RemoveAll(m => m.Add.Type == add.Type && m.Add.ApplyOn == add.ApplyOn);
                        model.Add(new ModelAffect(add));
                        break;
                    case RemoveOneOp one:
                        player.RemoveAffect(one.Type, one.ApplyOn);
                        model.RemoveAll(m => m.Add.Type == one.Type && m.Add.ApplyOn == one.ApplyOn);
                        break;
                    case RemoveTypeOp byType:
                        player.RemoveAffects(byType.Type);
                        model.RemoveAll(m => m.Add.Type == byType.Type && !m.Add.Passive);
                        break;
                    case AdvanceOp advance:
                        for (var s = 0; s < advance.Seconds; s++)
                        {
                            events.Update(Tick(1000));
                            model.RemoveAll(m => (m.Add.Sp && !hasSp) || --m.SecondsLeft == 0);
                        }

                        break;
                    case SpOp sp:
                        hasSp = !sp.Empty;
                        player.Mana = hasSp ? 1_000_000 : 0;
                        break;
                    case ClearPassiveOp:
                        player.ClearPassiveAffects();
                        model.RemoveAll(m => m.Add.Passive);
                        break;
                    case ClearAllOp:
                        player.ClearAffects();
                        model.Clear();
                        break;
                }

                foreach (var applyOn in AffectApplies)
                {
                    player.GetAffectBonus(applyOn).Should().Be(
                        model.Where(m => m.Add.ApplyOn == applyOn).Sum(m => m.Add.Value), $"{applyOn} after {op}");
                }
            }
        }, iter: 500, threads: 1, print: ops => string.Join(" ", ops.Select(x => x.ToString())));
        player.ClearAffects();
    }

    // S1-25: what the original's ClearAffect at death takes off and what it keeps
    [Theory]
    [InlineData(94u, false)] // a skill buff (the type is the skill)
    [InlineData(200u, false)] // speed potion
    [InlineData(209u, false)] // poison
    [InlineData(210u, false)] // stun
    [InlineData(220u, false)] // polymorph
    [InlineData(1000u, false)] // a quest affect
    [InlineData(215u, true)] // revive invisibility (never saved)
    [InlineData(222u, true)] // war flag (never saved)
    [InlineData(223u, true)] // chat block
    [InlineData(500u, true)] // premium
    [InlineData(512u, true)] // skill book bonus
    [InlineData(534u, true)] // auto HP potion
    [InlineData(599u, true)]
    public void Die_ClearsTheAffectsTheOriginalClears(uint type, bool kept)
    {
        var player = (PlayerEntity)_player;
        player.AddAffect(type, EApplyType.MOV_SPEED, 10, 0, 600, 0);
        player.AddAffect(7, EApplyType.ATTACK_SPEED, 5, 0, -1, 0, isPassive: true); // a passive skill

        player.Die();

        player.HasAffect(type).Should().Be(kept);
        player.GetAffectBonus(EApplyType.MOV_SPEED).Should().Be(kept ? 10 : 0);
        player.GetAffectBonus(EApplyType.ATTACK_SPEED).Should().Be(5, "passive skills are points in the original");
    }

    // S2-04, the original's ComputeSkill: a target from TargetRange + 50 on refuses the skill, here before its cost
    [Theory]
    [InlineData(349, true)]
    [InlineData(350, false)]
    public void UseActiveSkill_TargetPastItsRange_FailsWithoutCost(int distance, bool used)
    {
        var proto = PrepareBerserk();
        proto.Flags = 0;
        proto.TargetRange = 300;
        _player.Mana = 500;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY, At(distance)).Should().Be(used);

        (_player.Mana < 500).Should().Be(used);
        (AttackSpeedBonus > 0).Should().Be(used);
    }

    [Theory]
    [InlineData(true, 300)] // the skill is on the player: no target to reach
    [InlineData(false, 0)] // any distance, as the original's 0
    public void UseActiveSkill_SelfOnlyOrNoRange_IgnoresTheTarget(bool selfOnly, int range)
    {
        var proto = PrepareBerserk();
        proto.Flags = selfOnly ? ESkillFlags.SELF_ONLY : 0;
        proto.TargetRange = range;
        _player.Mana = 5000;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY, At(5000)).Should().BeTrue();
    }

    private IEntity At(int distance)
    {
        var target = Substitute.For<IEntity>();
        target.PositionX.Returns(_player.PositionX + distance);
        target.PositionY.Returns(_player.PositionY);
        return target;
    }

    /// <summary>
    /// As the original's ComputeAffect: Berserk and a speed potion change the speeds, which go out (CharacterUpdate)
    /// when the affect starts, when it runs out and when the player dies
    /// </summary>
    [Fact]
    public void Affects_ChangeTheSpeedsAndSendThemOnStartExpiryAndDeath()
    {
        var player = (PlayerEntity)_player;
        var sent = ((MockedGameConnection)_connection).SentPackets;
        var (movement, attack) = (player.MovementSpeed, player.AttackSpeed);
        PrepareBerserk();
        player.Mana = 500;

        player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
        player.AttackSpeed.Should().BeGreaterThan(attack);
        sent.OfType<CharacterUpdate>().Last().AttackSpeed.Should().Be(player.AttackSpeed);

        _services.GetRequiredService<EventSystem>().Update(Tick(TimeSpan.FromMinutes(10).TotalMilliseconds));
        AttackSpeedBonus.Should().Be(0, "Berserk ran out");
        player.AttackSpeed.Should().Be(attack);
        sent.OfType<CharacterUpdate>().Last().AttackSpeed.Should().Be(attack);

        player.AddAffect(200, EApplyType.MOV_SPEED, 40, (uint)EAffectFlags.MOVEMENT_SPEED_POTION, 600, 0);
        player.MovementSpeed.Should().BeGreaterThan(movement);
        sent.OfType<CharacterUpdate>().Last().MoveSpeed.Should().Be(player.MovementSpeed);

        player.Die();
        player.MovementSpeed.Should().Be(movement);
        sent.OfType<CharacterUpdate>().Last().MoveSpeed.Should().Be(movement);
        var updates = sent.OfType<CharacterUpdate>().Count();

        player.AddAffect(300, EApplyType.MAX_HP, 10, 0, 600, 0);
        sent.OfType<CharacterUpdate>().Count().Should().Be(updates, "no speed changed: nothing more to send");
    }

    [Fact]
    public void UseActiveSkill_DeadFailsWithoutCost()
    {
        PrepareBerserk();
        _player.Mana = 500;
        _player.Die();

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeFalse();
        _player.Mana.Should().Be(500);
        AttackSpeedBonus.Should().Be(0);
    }

    [Theory]
    [InlineData(PlayerEntity.AFFECT_STUN, 0u)]
    [InlineData(PlayerEntity.AFFECT_POLYMORPH, 0u)]
    [InlineData(300u, (uint)EAffectFlags.STUN)] // any affect with the stun flag
    public void UseActiveSkill_StunnedOrPolymorphedFailsWithoutCost(uint type, uint flag)
    {
        PrepareBerserk();
        _player.Mana = 500;
        var player = (PlayerEntity)_player;
        player.AddAffect(type, EApplyType.NONE, 0, flag, 10, 0, evenIfZero: true);

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeFalse();
        _player.Mana.Should().Be(500);
        AttackSpeedBonus.Should().Be(0);

        // the state, not something else, refused it: once it ends the skill goes
        player.RemoveAffect(type, EApplyType.NONE);
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
    }

    [Fact]
    public void UseActiveSkill_WithoutEnoughSp_FailsWithoutCooldown()
    {
        PrepareBerserk();
        _player.Mana = 119;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeFalse();
        _player.Mana.Should().Be(119);
        AttackSpeedBonus.Should().Be(0);

        // the failed cast did not start the cooldown
        _player.Mana = 120;
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
        _player.Mana.Should().Be(0);
    }

    [Fact]
    public void UseActiveSkill_SpendsSpCostAndAppliesBuff()
    {
        PrepareBerserk();
        _player.Mana = 500;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();

        _player.Mana.Should().Be(380);
        AttackSpeedBonus.Should().Be(25);
        // on cooldown: no second cast and no second payment
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeFalse();
        _player.Mana.Should().Be(380);
    }

    [Fact]
    public void UseActiveSkill_GrandMasterUsesGrandMasterCostAndMasterBonus()
    {
        var proto = PrepareBerserk(ESkillLevel.GRAND_MASTER_G1, ESkillMasterType.GRAND_MASTER);
        proto.GrandMasterAddSpCostPoly = "100+150*k";
        proto.MasterBonusPoly = "60*k";
        _player.Mana = 500;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();

        // k at G1 = 0.82: 100 + 150 * 0.82 = 223 (the normal cost would be 164); 60 * 0.82 = 49
        _player.Mana.Should().Be(277);
        AttackSpeedBonus.Should().Be(49);
    }

    [Fact]
    public void UseActiveSkill_ToggleSwitchesOffWithoutCost()
    {
        var proto = PrepareBerserk();
        proto.Flags |= ESkillFlags.TOGGLE;
        _player.Mana = 500;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
        _player.Mana.Should().Be(380);
        AttackSpeedBonus.Should().Be(25);

        // a second use switches it off even while the cooldown runs, and costs nothing
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
        _player.Mana.Should().Be(380);
        AttackSpeedBonus.Should().Be(0);
    }

    [Fact]
    public void UseActiveSkill_InvalidBuffFormulaFailsWithoutCostOrCooldown()
    {
        var proto = PrepareBerserk();
        proto.PointPoly = "50*k+unknown";
        _player.Mana = 500;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeFalse();
        _player.Mana.Should().Be(500);

        proto.PointPoly = "50*k";
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
    }

    [Fact]
    public void UseActiveSkill_DrainsSpEverySecondAndEndsWhenItRunsOut()
    {
        var proto = PrepareBerserk();
        proto.DurationSpCostPoly = "10";
        _player.Mana = 135;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
        _player.Mana.Should().Be(15);

        _services.GetRequiredService<EventSystem>().Update(Tick(1000));
        _player.Mana.Should().Be(5);
        AttackSpeedBonus.Should().Be(25);

        _services.GetRequiredService<EventSystem>().Update(Tick(1000));
        _player.Mana.Should().Be(5);
        AttackSpeedBonus.Should().Be(0);
    }

    [Fact]
    public void UseActiveSkill_ToggleOnAgainDuringCooldownFailsWithoutCost()
    {
        var proto = PrepareBerserk();
        proto.Flags |= ESkillFlags.TOGGLE;
        _player.Mana = 500;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();

        // switched off, but the cooldown of the first cast still runs
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeFalse();
        _player.Mana.Should().Be(380);
        AttackSpeedBonus.Should().Be(0);
    }

    [Fact]
    public void UseActiveSkill_ToggleOffKeepsPassiveAffectOfTheSameType()
    {
        var proto = PrepareBerserk();
        proto.Flags |= ESkillFlags.TOGGLE;
        var player = (PlayerEntity)_player;
        player.AddAffect((uint)ESkill.BERSERKER_FURY, EApplyType.MOV_SPEED, 7, 0, -1, 0, isPassive: true);
        _player.Mana = 500;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();

        AttackSpeedBonus.Should().Be(0);
        player.GetAffectBonus(EApplyType.MOV_SPEED).Should().Be(7);
    }

    [Fact]
    public void UseActiveSkill_PaysWithHpWhenTheSkillUsesHp()
    {
        var proto = PrepareBerserk();
        proto.Flags |= ESkillFlags.USE_HP_AS_COST;
        _player.Mana = 500;
        _player.Health = 121;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();

        _player.Health.Should().Be(1);
        _player.Mana.Should().Be(500);
        AttackSpeedBonus.Should().Be(25);
    }

    [Fact]
    public void UseActiveSkill_WithHpAtOrBelowTheCostFailsWithoutEffect()
    {
        var proto = PrepareBerserk();
        proto.Flags |= ESkillFlags.USE_HP_AS_COST;
        _player.Mana = 500;
        _player.Health = 120;

        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeFalse();

        _player.Health.Should().Be(120);
        _player.Mana.Should().Be(500);
        AttackSpeedBonus.Should().Be(0);
    }

    [Fact]
    public void Despawn_StopsTheSpDrain()
    {
        var proto = PrepareBerserk();
        proto.DurationSpCostPoly = "10";
        _player.Mana = 500;
        _player.Skills.UseActiveSkill(ESkill.BERSERKER_FURY).Should().BeTrue();

        ((PlayerEntity)_player).OnDespawn();
        _services.GetRequiredService<EventSystem>().Update(Tick(1000));

        _player.Mana.Should().Be(380);
        AttackSpeedBonus.Should().Be(0);
    }

    [Theory]
    [InlineData(68000, 100, 68000)]
    [InlineData(68000, 200, 34000)]
    [InlineData(68000, 125, 54400)]
    [InlineData(68000, 130, 51680)]
    [InlineData(68000, 80, 81600)]
    public void CooldownShrinksWithCastSpeed(int milliseconds, int castSpeed, int expected)
    {
        PlayerSkills.CooldownForCastSpeed(milliseconds, castSpeed).Should().Be(expected);
    }

    // The player is a warrior with the default jobs, the original JobInitialPoints:
    // 600 HP + 40 per HT + 36..44 per level, 200 SP + 20 per IQ + 18..22 per level

    /// <summary>Fixed draws (then the top of the range); returns the ranges that were drawn.</summary>
    private List<(int Min, int Max)> UseFixedDraws(params int[] draws)
    {
        var ranges = new List<(int Min, int Max)>();
        var queue = new Queue<int>(draws);
        ((PlayerEntity)_player).RollInclusive = (min, max) =>
        {
            ranges.Add((min, max));
            return queue.Count > 0 ? queue.Dequeue() : max;
        };
        return ranges;
    }

    [Fact]
    public void LevelUp_DrawsHpAndSpOnceAndKeepsThem()
    {
        var ranges = UseFixedDraws(37, 21);

        _player.AddPoint(EPoint.EXPERIENCE, 1000);

        _player.Player.Level.Should().Be(2);
        ranges.Should().Equal((36, 44), (18, 22));
        _player.Player.RandomHp.Should().Be(37);
        _player.Player.RandomSp.Should().Be(21);
        // start + draws + HT 1 * 40 (IQ 1 * 20); the level-up refills both
        _player.Player.MaxHp.Should().Be(600 + 37 + 40);
        _player.Player.MaxSp.Should().Be(200 + 21 + 20);
        _player.Health.Should().Be(677);
        _player.Mana.Should().Be(241);
    }

    [Fact]
    public void RecalculatingMaxHpAndSp_NeverDrawsAgain()
    {
        var ranges = UseFixedDraws(37, 21);
        _player.AddPoint(EPoint.EXPERIENCE, 1000);

        _player.AddPoint(EPoint.HT, 1);
        _player.AddPoint(EPoint.IQ, 1);

        ranges.Should().HaveCount(2);
        _player.Player.MaxHp.Should().Be(600 + 37 + 2 * 40);
        _player.Player.MaxSp.Should().Be(200 + 21 + 2 * 20);
    }

    [Fact]
    public void SettingTheLevel_DrawsOnceForTheLevelsAboveOne()
    {
        UseFixedDraws();

        _player.SetPoint(EPoint.LEVEL, 10);

        // like the original's point reset: (level - 1) * one draw (here the top of the range)
        _player.Player.RandomHp.Should().Be(9 * 44);
        _player.Player.RandomSp.Should().Be(9 * 22);
        _player.Player.MaxHp.Should().Be(600 + 9 * 44 + 40);
        _player.Player.MaxSp.Should().Be(200 + 9 * 22 + 20);
    }

    // like the original's do_stat_reset (GM): the /stat- resets become 12, the stats stay
    [Fact]
    public async Task StatReset_SetsTwelveResetsAsync()
    {
        _player.Player.StatResetCount = 3;
        _player.Player.Ht = 10;
        _player.Player.AvailableStatusPoints = 0;

        await _commandManager.HandleAsync(_connection, "/stat_reset");

        _player.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(12);
        _player.GetPoint(EPoint.HT).Should().Be(10);
        _player.GetPoint(EPoint.STATUS_POINTS).Should().Be(0);
    }

    // S1-67: like the original's point reset (ResetPoint), /stat_reset_full fills HP and SP up to the new max
    [Fact]
    public async Task StatReset_FillsHpAndSpAsync()
    {
        _player.AddPoint(EPoint.HT, 10);
        _player.AddPoint(EPoint.IQ, 10);
        _player.Health = 1;
        _player.Mana = 1;

        await _commandManager.HandleAsync(_connection, "/stat_reset_full");

        _player.Health.Should().Be(_player.GetPoint(EPoint.MAX_HP));
        _player.Mana.Should().Be(_player.GetPoint(EPoint.MAX_SP));
        _player.Health.Should().BeGreaterThan(1);
        _player.Mana.Should().BeGreaterThan(1);
    }

    // S1-55: /stat_reset_full puts HT and IQ back, so max HP/SP follow at once (no relog) and HP/SP stay below them
    [Fact]
    public async Task StatReset_RecalculatesMaxHpAndSpAsync()
    {
        var job = _services.GetRequiredService<IJobManager>().Get(_player.Player.PlayerClass)!;
        var ranges = UseFixedDraws(37, 21);
        _player.AddPoint(EPoint.EXPERIENCE, 1000);
        _player.AddPoint(EPoint.HT, 10);
        _player.AddPoint(EPoint.IQ, 10);
        _player.Health = _player.Player.MaxHp;
        _player.Mana = _player.Player.MaxSp;

        await _commandManager.HandleAsync(_connection, "/stat_reset_full");

        ranges.Should().HaveCount(2, "the reset draws nothing");
        _player.Player.Ht.Should().Be(job.Ht);
        _player.Player.Iq.Should().Be(job.Iq);
        var maxHp = job.StartHp + 37 + job.HpPerHt * job.Ht;
        var maxSp = job.StartSp + 21 + job.SpPerIq * job.Iq;
        _player.Player.MaxHp.Should().Be(maxHp);
        _player.Player.MaxSp.Should().Be(maxSp);
        _player.Health.Should().Be(maxHp);
        _player.Mana.Should().Be(maxSp);
    }

    private TickContext Tick(double elapsedMilliseconds = 0)
    {
        var delta = TimeSpan.FromMilliseconds(elapsedMilliseconds);
        _timeProvider.Advance(delta);
        var now = _clock.Now;
        return new TickContext(_clock, delta, now);
    }

    // S1-60 step 3: the rest of the packets (items, chat and the commands, the entry into the game) and the logout
    // run on the tick. One test per path, as for step 2; on a path that touches the world off the tick, the debug
    // checks (SimulationThread.AssertTick: spawn, despawn, placement, HP, affects) throw.

    private const uint AFFECT_BOOK = 71094; // the original's skill book bonus item: USE_AFFECT 512

    /// <summary>
    /// The tick on a thread of its own, updating the world as GameServer.RunTicks does; the work goes to it as the
    /// connection hands its packets over (GameConnection.OnReceiveAsync). Returns the tick's thread.
    /// </summary>
    private async Task<int> OnTheTickAsync(IWorld world, params Func<Task>[] work)
    {
        var simulation = _services.GetRequiredService<SimulationThread>();
        using var entered = new ManualResetEventSlim();
        var done = false;
        var tickThread = 0;
        var tick = new Thread(() =>
        {
            tickThread = Environment.CurrentManagedThreadId;
            simulation.Enter();
            entered.Set();
            try
            {
                while (!Volatile.Read(ref done))
                {
                    world.Update(Tick());
                    Thread.Sleep(1);
                }
            }
            finally
            {
                simulation.Exit();
            }
        }) { IsBackground = true };
        tick.Start();
        entered.Wait(TestContext.Current.CancellationToken);
        try
        {
            await Task.WhenAll(work.Select(w => Task.Run(() => ((PlayerEntity)_player).RunOnTheTickAsync(w))))
                .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally
        {
            Volatile.Write(ref done, true);
            tick.Join(TimeSpan.FromSeconds(10)).Should().BeTrue();
        }

        return tickThread;
    }

    private async Task<IWorld> PrepareWorldWithThePlayerAsync()
    {
        var world = await PrepareWorldAsync();
        world.SpawnEntity(_player);
        world.Update(Tick()); // spawn entities
        _player.Map.Should().NotBeNull();
        return world;
    }

    private void ShouldAllBeSentFrom(int thread)
    {
        var connection = (MockedGameConnection)_connection;
        connection.SentMessages.Should().NotContain(x => x.Message.StartsWith("Failed to execute command"));
        connection.SentOn.Should().OnlyContain(t => t == thread, "what the work sends, it sends from the tick");
    }

    [Theory]
    [InlineData("/kill {0}")]
    [InlineData("/reset")]
    [InlineData("/weaken")]
    [InlineData("/affect MOV_SPEED 10")]
    [InlineData("/aggregate")]
    [InlineData("/forgetme")]
    [InlineData("/kill {0}", "/restart_here")]
    [InlineData("/kill {0}", "/restart_town")]
    public async Task GmCommands_RunOnTheTickAsync(params string[] commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var world = await PrepareWorldWithThePlayerAsync();
        ((MockedGameConnection)_connection).SentOn.Clear();

        var tick = await OnTheTickAsync(world, async () =>
        {
            foreach (var command in commands)
            {
                await _commandManager.HandleAsync(_connection, string.Format(null, command, $"\"{_player.Name}\""));
            }
        });

        ShouldAllBeSentFrom(tick);
        if (commands[0] == "/reset") _player.Health.Should().Be(_player.GetPoint(EPoint.MAX_HP));
        if (commands[^1] == "/kill {0}") _player.Dead.Should().BeTrue();
        if (commands.Length == 2) _player.Dead.Should().BeFalse("respawned");
    }

#if DEBUG
    [Fact]
    public async Task AGmCommandOffTheTick_IsCaughtByTheDebugCheckAsync()
    {
        var world = await PrepareWorldWithThePlayerAsync();

        // the GM's own thread, as before step 3, while the tick runs
        var offTheTick = () => Task.Run(() => _commandManager.HandleAsync(_connection, "/reset"));

        await FluentActions.Awaiting(() => OnTheTickAsync(world, offTheTick)).Should()
            .ThrowAsync<InvalidOperationException>().WithMessage("Health ran on thread *");
    }
#endif

    [Fact]
    public async Task Chat_RunsOnTheTickAsync()
    {
        var world = await PrepareWorldWithThePlayerAsync();
        var handler = new ChatIncomingHandler(_commandManager, _services.GetRequiredService<IChatManager>(),
            NullLogger<ChatIncomingHandler>.Instance, _itemManager);
        var connection = (MockedGameConnection)_connection;
        connection.SentOn.Clear();

        var tick = await OnTheTickAsync(world,
            () => handler.ExecuteAsync(new GamePacketContext<ChatIncoming>(
                new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "olá" }, _connection)),
            () => handler.ExecuteAsync(new GamePacketContext<ChatIncoming>(
                new ChatIncoming { MessageType = ChatMessageType.NORMAL, Message = "/reset" }, _connection)));

        ShouldAllBeSentFrom(tick);
        connection.SentMessages.Should().Contain(x => x.Message.EndsWith(": olá"));
    }

    private async Task<ItemInstance> GiveTheAffectBookAsync(Func<Task> delete)
    {
        _itemManager.GetItem(AFFECT_BOOK).Returns(new ItemData
        {
            Id = AFFECT_BOOK, Type = (byte)EItemType.USE, Subtype = 8, Size = 1,
            Values = [(int)PlayerSkills.AFFECT_SKILL_BOOK_BONUS, 0, 0, 536870911, 0, 0]
        });
        // the use deletes the last one of the stack: off the tick, then back to it for the affect
        _services.GetRequiredService<IItemRepository>().DeleteItemAsync(Arg.Any<ItemInstance>()).Returns(_ => delete());
        var book = new ItemInstance { Id = Guid.NewGuid(), ItemId = AFFECT_BOOK, Count = 1, PlayerId = _player.Player.Id };
        (await _player.Inventory.PlaceItemAsync(book)).Should().BeTrue();
        return book;
    }

    private Task UseAsync(ItemInstance item)
    {
        var (window, position) = _player.ToClientItemPosition(item.Window, item.Position);
        return new ItemUseHandler(_itemManager, NullLogger<ItemUseHandler>.Instance,
                _services.GetRequiredService<IOptions<GameOptions>>())
            .ExecuteAsync(new GamePacketContext<ItemUse>(new ItemUse { Window = window, Position = position },
                _connection));
    }

    [Fact]
    public async Task ItemUse_AddsItsAffectOnTheTick_AfterTheDatabaseAsync()
    {
        var world = await PrepareWorldWithThePlayerAsync();
        var book = await GiveTheAffectBookAsync(() => Task.Delay(5));
        ((MockedGameConnection)_connection).SentOn.Clear();

        var tick = await OnTheTickAsync(world, () => UseAsync(book));

        ((PlayerEntity)_player).HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE).Should()
            .BeTrue("added on the tick after the delete: off it, AddAffect throws (debug)");
        ShouldAllBeSentFrom(tick);
    }

    [Fact]
#pragma warning disable VSTHRD003 // the test's own completions: the database the use waits for, and its start
    public async Task ItemUse_WhileTheConnectionCloses_ThrowsNothingAndUsesTheItemOnceAsync()
    {
        var world = await PrepareWorldWithThePlayerAsync();
        var deleting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var book = await GiveTheAffectBookAsync(async () =>
        {
            deleting.TrySetResult();
            await release.Task;
        });

        // the use waits for the database; meanwhile the socket ends and the logout runs (GameConnection.OnCloseAsync)
        await OnTheTickAsync(world,
            () => UseAsync(book),
            async () =>
            {
                await deleting.Task;
                await world.DespawnPlayerAsync(_player);
                release.SetResult();
            });

        world.GetPlayer(_player.Name).Should().BeNull("logged out");
        await _services.GetRequiredService<IItemRepository>().Received(1).DeleteItemAsync(book);
    }
#pragma warning restore VSTHRD003

    [Fact]
    public async Task Despawn_AfterThePositionLeftTheMap_TakesThePlayerOutOfTheMapItWasSpawnedOnAsync()
    {
        var home = MapAt("home", 0);
        var elsewhere = MapAt("elsewhere", Map.MAP_UNIT);
        var atlas = Substitute.For<IAtlasProvider>();
        var services = Substitute.For<IServiceProvider>();
        services.GetService(typeof(IAtlasProvider)).Returns(atlas);
        var world = new World(NullLogger<World>.Instance, _itemManager, _services.GetRequiredService<ICacheManager>(),
            Substitute.For<ISpawnGroupProvider>(), services, Substitute.For<INpcShopProvider>(),
            Substitute.For<IPartyManager>());
        atlas.GetAsync(world).Returns([home, elsewhere]);
        await world.LoadAsync(TestContext.Current.CancellationToken);
        var player = (PlayerEntity)_player;
        (player.PositionX, player.PositionY) = (1, 1);
        world.SpawnEntity(_player);
        player.PositionX = (int)Map.MAP_UNIT + 1; // before the map's update sets Map

        await world.DespawnPlayerAsync(_player);

        home.Received(1).DespawnEntity(_player);
        elsewhere.DidNotReceive().DespawnEntity(_player);

        static IMap MapAt(string name, uint x)
        {
            var map = Substitute.For<IMap>();
            map.Name.Returns(name);
            map.Position.Returns(new Coordinates(x, 0));
            map.UnitX.Returns(x / Map.MAP_UNIT);
            map.Width.Returns(1u);
            map.Height.Returns(1u);
            return map;
        }
    }

    [Fact]
    public async Task Pong_WhileThePlayerIsBeingSavedOnItsWayOut_RenewsTheHoldOfTheSessionAsync()
    {
        _connection.SessionKey = 7;
        var shared = _services.GetRequiredService<ICacheManager>().Shared;
        var leaving = new TaskCompletionSource();
        ((PlayerEntity)_player).Leaving = leaving.Task;
        var pong = () => new PongHandler(NullLogger<PongHandler>.Instance, _services.GetRequiredService<ICacheManager>())
            .ExecuteAsync(new GamePacketContext<Pong>(new Pong(), _connection));

        await pong();
        await shared.DidNotReceiveWithAnyArgs().ExpireAsync(default!, default);
        await shared.Received(1).ExpireIfEqualsAsync($"account:token:{_connection.AccountId}", 7u,
            TimeSpan.FromMinutes(5));

        leaving.SetResult(); // back in the character selection
        await pong();
        await shared.Received(1).ExpireAsync($"account:token:{_connection.AccountId}", Arg.Any<TimeSpan>());
    }

    [Fact]
    public async Task EnterGame_SpawnsThePlayerOnTheTickAsync()
    {
        var world = await PrepareWorldAsync();
        var handler = new EnterGameHandler(NullLogger<EnterGameHandler>.Instance, world,
            _services.GetRequiredService<ICacheManager>());
        _connection.Phase = EPhase.LOADING;
        var enter = () => handler.ExecuteAsync(new GamePacketContext<EnterGame>(new EnterGame(), _connection));

        var tick = await OnTheTickAsync(world, enter);

        world.GetPlayer(_player.Name).Should().BeSameAs(_player);
        ShouldAllBeSentFrom(tick);
    }

    // #160 review (aa840f6b): the logout ran while EnterGame awaited the cache, then EnterGame spawned a player with
    // no connection that never left the world
    [Fact]
#pragma warning disable VSTHRD003, CA2012 // the test's own completions; the substitute's ValueTask is awaited once
    public async Task EnterGame_WhileTheConnectionCloses_LeavesNoGhostAsync()
    {
        var world = await PrepareWorldAsync();
        var setting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cache = _services.GetRequiredService<ICacheManager>();
        cache.Server.SetAsync(Arg.Is<string>(k => k.EndsWith(":loggedInTime")), Arg.Any<object>())
            .Returns(_ => new ValueTask<string>(WaitAsync()));

        async Task<string> WaitAsync()
        {
            setting.TrySetResult();
            await release.Task;
            return "OK";
        }

        var handler = new EnterGameHandler(NullLogger<EnterGameHandler>.Instance, world, cache);
        _connection.Phase = EPhase.LOADING;

        await OnTheTickAsync(world,
            () => handler.ExecuteAsync(new GamePacketContext<EnterGame>(new EnterGame(), _connection)),
            async () =>
            {
                await setting.Task;
                await world.DespawnPlayerAsync(_player); // the socket ended: GameConnection.OnCloseAsync
                release.SetResult();
            });

        world.GetPlayer(_player.Name).Should().BeNull("logged out while entering: no ghost in the world");
        _player.Map.Should().BeNull();
    }

    [Fact]
    public async Task EnterGame_AfterTheConnectionClosed_SpawnsNothingAsync()
    {
        var world = await PrepareWorldAsync();
        var handler = new EnterGameHandler(NullLogger<EnterGameHandler>.Instance, world,
            _services.GetRequiredService<ICacheManager>());
        _connection.Phase = EPhase.LOADING;

        // the close came first, before the EnterGame began
        await OnTheTickAsync(world, async () =>
        {
            await world.DespawnPlayerAsync(_player);
            await handler.ExecuteAsync(new GamePacketContext<EnterGame>(new EnterGame(), _connection));
        });

        world.GetPlayer(_player.Name).Should().BeNull();
    }
#pragma warning restore VSTHRD003, CA2012

#if DEBUG
    [Fact]
    public async Task EnterGameOffTheTick_IsCaughtByTheDebugCheckAsync()
    {
        var world = await PrepareWorldAsync();
        var handler = new EnterGameHandler(NullLogger<EnterGameHandler>.Instance, world,
            _services.GetRequiredService<ICacheManager>());
        var offTheTick = () => Task.Run(() =>
            handler.ExecuteAsync(new GamePacketContext<EnterGame>(new EnterGame(), _connection)));

        // S1-53: two of these at once wrote World._players from two connections
        await FluentActions.Awaiting(() => OnTheTickAsync(world, offTheTick)).Should()
            .ThrowAsync<InvalidOperationException>().WithMessage("SpawnEntity ran on thread *");
    }
#endif
}
