using AwesomeAssertions;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Caching;
using QuantumCore.Caching.InMemory;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Core.Event;

namespace Game.Tests;

/// <summary>
/// Drop/pickup against a real <see cref="ItemRepository"/> (SQLite) and an in-memory cache.
/// </summary>
public class ItemDropPersistenceTests : IAsyncLifetime
{
    private const uint PLAYER_ID = 1;
    private const uint VNUM = 27001;

    private readonly ServiceProvider _services;
    private readonly AsyncServiceScope _scope;
    private readonly GameDbContext _db;
    private readonly PlayerEntity _player;
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly IItemManager _itemManager;
    private readonly IWorld _world = Substitute.For<IWorld>();
    private readonly FakeTimeProvider _time = new();
    private readonly ServerClock _clock;
    private readonly EventSystem _events;
    private uint _vid;

    public ItemDropPersistenceTests()
    {
        var itemManager = Substitute.For<IItemManager, ILoadable>();
        itemManager.GetItem(Arg.Any<uint>()).Returns(call => new ItemData { Id = call.Arg<uint>(), Size = 1 });
        itemManager.CreateItem(Arg.Any<ItemData>(), Arg.Any<byte>())
            .Returns(call => new ItemInstance { ItemId = call.Arg<ItemData>().Id, Count = call.Arg<byte>() });

        _itemManager = itemManager;
        _services = new ServiceCollection()
            .AddCoreServices(new ConfigurationBuilder().Build())
            .AddGameServices()
            .AddSingleton(Substitute.For<IServerBase>())
            .AddQuantumCoreTestLogger()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
                .AddQuantumCoreDefaults()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "Database:Provider", "sqlite" },
                    { "Database:ConnectionString", "Data Source=item_drop.db" },
                    { "Game:Drops:OwnershipSeconds", "7" }, // not the default (30), to see it is read
                })
                .Build())
            .AddKeyedSingleton<IRedisStore>(CacheStoreType.SHARED, new InMemoryRedisStore())
            .AddKeyedSingleton<IRedisStore>(CacheStoreType.SERVER, new InMemoryRedisStore())
            .Replace(new ServiceDescriptor(typeof(IItemManager), _ => itemManager, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => Substitute.For<IExperienceManager>(),
                ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .AddSingleton<EventSystem>()
            .Replace(new ServiceDescriptor(typeof(IWorld), _ => _world, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(TimeProvider), _ => _time, ServiceLifetime.Singleton))
            .BuildServiceProvider();
        _world.GenerateVid().Returns(_ => ++_vid);
        _clock = new ServerClock(_time);
        _events = _services.GetRequiredService<EventSystem>();

        _scope = _services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<GameDbContext>();
        _player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            _connection);
        _connection.Player.Returns(_player);
    }

    public async ValueTask InitializeAsync()
    {
        await _db.Database.EnsureDeletedAsync();
        await _db.Database.EnsureCreatedAsync(); // seeds player 1 ("Admin"), the owner used here
    }

    public async ValueTask DisposeAsync()
    {
        _player.Dispose();
        await _db.DisposeAsync();
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    private async Task<ItemInstance> GiveStackAsync(byte count)
    {
        var item = new ItemInstance { ItemId = VNUM, Count = count };
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        return item;
    }

    private static GroundItem Ground(ItemInstance item, uint amount, int x = 0, string? owner = null) =>
        new(Substitute.For<IAnimationManager>(), 100, item, amount, owner) { PositionX = x };

    private Task<Item[]> RowsAsync() => _db.Items.AsNoTracking().Where(x => x.ItemId == VNUM).ToArrayAsync();

    [Fact]
    public async Task DropWholeStack_KeepsOtherStacksOfSameItem()
    {
        var dropped = await GiveStackAsync(5);
        var kept = await GiveStackAsync(7);

        await _player.DropItemAsync(dropped, 5);

        var rows = await RowsAsync();
        rows.Should().ContainSingle().Which.Id.Should().Be(kept.Id);
    }

    [Fact]
    public async Task DropWholeStack_ThenPickup_ItemIsBackInDatabase()
    {
        var item = await GiveStackAsync(5);
        await _player.DropItemAsync(item, 5);
        (await RowsAsync()).Should().BeEmpty();

        _player.Map = Substitute.For<IMap>();
        await _player.PickupAsync(Ground(item, 5));

        var row = (await RowsAsync()).Should().ContainSingle().Which;
        row.Id.Should().Be(item.Id);
        row.PlayerId.Should().Be(PLAYER_ID);
        row.Count.Should().Be(5);
        row.Window.Should().Be((byte)WindowType.INVENTORY);

        // A fresh load (relog, same cache) sees the picked-up item.
        using var relogged = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await relogged.Inventory.LoadAsync();
        relogged.Inventory.Items.Should().ContainSingle(x => x.Id == item.Id);
    }

    // SEC-17: the map only removes the item on the next tick, so all 5 requests of one write see it.
    [Fact]
    public async Task PickupSameItemFiveTimes_CreditsOnce()
    {
        _player.Map = Substitute.For<IMap>();
        var groundItem = Ground(new ItemInstance { ItemId = VNUM, Count = 200 }, 200);

        for (var i = 0; i < 5; i++)
        {
            await _player.PickupAsync(groundItem);
        }

        _player.Inventory.Items.Should().ContainSingle(x => x.ItemId == VNUM);
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(200);
        _player.Map.Received(1).DespawnEntity(groundItem);
    }

    // SEC-17
    [Fact]
    public async Task PickupSameGoldFiveTimes_CreditsOnce()
    {
        _player.Map = Substitute.For<IMap>();
        _player.SetPoint(EPoint.GOLD, 0);
        var groundItem = Ground(new ItemInstance { ItemId = 1 }, 1000);

        for (var i = 0; i < 5; i++)
        {
            await _player.PickupAsync(groundItem);
        }

        _player.GetPoint(EPoint.GOLD).Should().Be(1000);
    }

    // SEC-17 / SEC-52 (security-engineer, PR review of S1-12): two players take the same whole stack at once.
    [Fact]
    public async Task TwoPlayersPickupSameStackInParallel_OnlyOneGetsIt()
    {
        _db.Players.Add(new Player
        {
            Id = 2, AccountId = Guid.NewGuid(), Name = "Other", Empire = EEmpire.CHUNJO, CreatedAt = default,
            UpdatedAt = default, PlayerClass = 0, SkillGroup = 0, PlayTime = 0, Level = 1, Experience = 0,
            Gold = 0, St = 0, Ht = 0, Dx = 0, Iq = 0, PositionX = 0, PositionY = 0, Health = 1, Mana = 1,
            Stamina = 0, BodyPart = 0, HairPart = 0, GivenStatusPoints = 0, AvailableStatusPoints = 0,
            AvailableSkillPoints = 0
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        using var other = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = 2, Name = "Other", Empire = EEmpire.CHUNJO }, Substitute.For<IGameConnection>());
        _player.Map = other.Map = Substitute.For<IMap>();
        var groundItem = Ground(new ItemInstance { ItemId = VNUM, Count = 50 }, 50);

        await Task.WhenAll(Task.Run(() => _player.PickupAsync(groundItem), TestContext.Current.CancellationToken),
            Task.Run(() => other.PickupAsync(groundItem), TestContext.Current.CancellationToken));

        (_player.Inventory.Items.Count(x => x.ItemId == VNUM) + other.Inventory.Items.Count(x => x.ItemId == VNUM))
            .Should().Be(1);
        (await RowsAsync()).Should().ContainSingle();
    }

    // SEC-17: no space frees the claim, so the item can still be picked up later.
    [Fact]
    public async Task PickupWithoutSpace_ItemStaysPickable()
    {
        const uint tooBig = 27002;
        _itemManager.GetItem(tooBig).Returns(new ItemData { Id = tooBig, Size = 50 }); // fits no page
        _player.Map = Substitute.For<IMap>();
        var groundItem = Ground(new ItemInstance { ItemId = tooBig, Count = 1 }, 1);

        await _player.PickupAsync(groundItem);
        _player.Inventory.Items.Should().BeEmpty();

        _itemManager.GetItem(tooBig).Returns(new ItemData { Id = tooBig, Size = 1 }); // space freed
        await _player.PickupAsync(groundItem);
        _player.Inventory.Items.Should().ContainSingle(x => x.ItemId == tooBig);
    }

    // SEC-18: boundary of the original's 300.
    [Theory]
    [InlineData(300, true)]
    [InlineData(301, false)]
    public async Task PickupRange_Boundary(int x, bool picked)
    {
        _player.Map = Substitute.For<IMap>();

        await _player.PickupAsync(Ground(new ItemInstance { ItemId = VNUM, Count = 1 }, 1, x));

        _player.Inventory.Items.Any(i => i.ItemId == VNUM).Should().Be(picked);
    }

    // SEC-18
    [Fact]
    public async Task PickupFromFar_Ignored()
    {
        _player.Map = Substitute.For<IMap>();
        _player.SetPoint(EPoint.GOLD, 0);

        await _player.PickupAsync(Ground(new ItemInstance { ItemId = VNUM, Count = 1 }, 1, x: 2000));
        await _player.PickupAsync(Ground(new ItemInstance { ItemId = 1 }, 1000, x: 2000));

        _player.Inventory.Items.Should().BeEmpty();
        _player.GetPoint(EPoint.GOLD).Should().Be(0);
        (await RowsAsync()).Should().BeEmpty();
    }

    // SEC-18: the owner check covers gold too.
    [Fact]
    public async Task PickupGoldOfOtherPlayer_Ignored()
    {
        _player.Map = Substitute.For<IMap>();
        _player.SetPoint(EPoint.GOLD, 0);

        await _player.PickupAsync(Ground(new ItemInstance { ItemId = 1 }, 1000, owner: "Killer"));
        _player.GetPoint(EPoint.GOLD).Should().Be(0);

        await _player.PickupAsync(Ground(new ItemInstance { ItemId = 1 }, 1000, x: 290, owner: "Dropper"));
        _player.GetPoint(EPoint.GOLD).Should().Be(1000);
    }

    // SEC-21: 0 drops the whole stack (like the original), never a 0-count item.
    [Fact]
    public async Task DropCountZero_DropsWholeStack()
    {
        var item = await GiveStackAsync(5);

        await _player.DropItemAsync(item, 0);

        item.Count.Should().Be(5);
        _player.Inventory.Items.Should().BeEmpty();
        (await RowsAsync()).Should().BeEmpty();
        _itemManager.DidNotReceive().CreateItem(Arg.Any<ItemData>(), 0);
    }

    // SEC-26
    [Theory]
    [InlineData(100, true)]
    [InlineData(999, true)]
    [InlineData(1000, false)]
    [InlineData(5000, false)]
    public void ShopOpen_OnlyNearTheNpc(int npcX, bool opens)
    {
        var npc = Substitute.For<IEntity>();
        npc.PositionX.Returns(npcX);
        _player.Map = Substitute.For<IMap>();
        _player.Map.GetEntity(77).Returns(npc);

        new Shop(_itemManager, NullLogger.Instance).Open(_player, 77);

        (_player.Shop is not null).Should().Be(opens);
    }

    // SEC-26: an unknown VID (e.g. the NPC just despawned) is not a reason to close the connection.
    [Fact]
    public async Task ClickNpcUnknownVid_Ignored()
    {
        _player.Map = Substitute.For<IMap>();
        _player.Map.GetEntity(999).Returns((IEntity?)null);

        await new ClickNpcHandler().ExecuteAsync(
            new GamePacketContext<ClickNpc>(new ClickNpc { Vid = 999 }, _connection),
            TestContext.Current.CancellationToken);

        _connection.DidNotReceive().Close(Arg.Any<bool>());
    }

    private (Shop Shop, IEntity Npc) OpenShopAtNpc()
    {
        var npc = Substitute.For<IEntity>();
        npc.PositionX.Returns(100);
        _player.Map = Substitute.For<IMap>();
        npc.Map.Returns(_player.Map);
        _player.Map.GetEntity(77).Returns(npc);
        var shop = new Shop(_itemManager, NullLogger.Instance);
        shop.AddItem(VNUM, 1, 10);
        shop.Open(_player, 77);
        _player.Shop.Should().BeSameAs(shop);
        return (shop, npc);
    }

    // SEC-26: the shop stays open until ShopClose, so buy is checked against the NPC again (2000, like the original).
    [Theory]
    [InlineData(2000, false, true)]
    [InlineData(2001, false, false)]
    [InlineData(100, true, false)] // NPC on another map
    public async Task ShopBuy_OnlyNearTheNpc(int npcX, bool otherMap, bool bought)
    {
        var (shop, npc) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        npc.PositionX.Returns(npcX);
        if (otherMap) npc.Map.Returns(Substitute.For<IMap>());

        await shop.BuyAsync(_player, 0, 1);

        _player.GetPoint(EPoint.GOLD).Should().Be(bought ? 990u : 1000u);
        _player.Inventory.Items.Any(i => i.ItemId == VNUM).Should().Be(bought);
    }

    [Fact]
    public async Task ShopBuyWithoutSpace_KeepsGold()
    {
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 50 }); // fits no inventory page

        await shop.BuyAsync(_player, 0, 1);

        _player.GetPoint(EPoint.GOLD).Should().Be(1000);
        _player.Inventory.Items.Should().BeEmpty();
        _connection.Received(1).Send(Arg.Any<ShopNoSpaceLeft>());
    }

    // SEC-26
    [Theory]
    [InlineData(2000, true)]
    [InlineData(2001, false)]
    public async Task ShopSell_OnlyNearTheNpc(int npcX, bool sold)
    {
        var item = await GiveStackAsync(1);
        var (shop, npc) = OpenShopAtNpc();
        npc.PositionX.Returns(npcX);

        await shop.SellAsync(_player, (byte)item.Position);

        _player.Inventory.Items.Any(i => i.Id == item.Id).Should().Be(!sold);
    }

    // S1-36: ground items, like the original (item.cpp StartDestroyEvent/SetOwnership, char_item.cpp)

    private Map NewMap() => new(Substitute.For<IMonsterManager>(), Substitute.For<IAnimationManager>(),
        Substitute.For<ICacheManager>(), _world, NullLogger.Instance, Substitute.For<ISpawnPointProvider>(),
        Substitute.For<IMapAttributeProvider>(), Substitute.For<IDropProvider>(), Substitute.For<IServerBase>(),
        "test", new Coordinates(), 1, 1, null, _services);

    /// <summary>Advances the clock, runs the timed events, then the map (like the game loop)</summary>
    private void Tick(Map map, TimeSpan delta)
    {
        _time.Advance(delta);
        var ctx = new TickContext(_clock, delta, _clock.Now);
        _events.Update(ctx);
        map.Update(ctx);
    }

    private static GroundItem[] GroundItems(Map map) => [.. map.Entities.OfType<GroundItem>()];

    private PlayerEntity OtherPlayer(uint id, string name, Map map)
    {
        var other = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = id, Name = name, Empire = EEmpire.CHUNJO }, Substitute.For<IGameConnection>());
        other.Map = map;
        return other;
    }

    [Fact]
    public async Task DroppedItem_DisappearsAfterFiveMinutes()
    {
        var map = NewMap();
        _player.Map = map;
        await _player.DropItemAsync(await GiveStackAsync(1), 1);

        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().ContainSingle();
        Tick(map, TimeSpan.FromSeconds(299));
        GroundItems(map).Should().ContainSingle();
        Tick(map, TimeSpan.FromSeconds(1));
        GroundItems(map).Should().BeEmpty();
    }

    [Fact]
    public void DroppedGold_DisappearsAfterTwoAndAHalfMinutes()
    {
        var map = NewMap();
        _player.Map = map;
        _player.SetPoint(EPoint.GOLD, 100);
        _player.DropGold(10);

        Tick(map, TimeSpan.FromSeconds(149));
        GroundItems(map).Should().ContainSingle();
        Tick(map, TimeSpan.FromSeconds(1));
        GroundItems(map).Should().BeEmpty();
    }

    [Fact]
    public void OwnershipSeconds_DefaultsToThirty() => new DropOptions().OwnershipSeconds.Should().Be(30);

    [Fact]
    public async Task MonsterDrop_OwnershipEndsAfterTheConfiguredTime_ThenAnyoneCanPickIt()
    {
        var map = NewMap();
        _player.Map = map;
        map.SpawnEntity(_player);
        map.AddGroundItem(new ItemInstance { ItemId = VNUM, Count = 1 }, 0, 0, 1, "Killer");
        Tick(map, TimeSpan.Zero);
        var ground = GroundItems(map).Single();

        await _player.PickupAsync(ground);
        _player.Inventory.Items.Should().BeEmpty("the killer owns it for Game:Drops:OwnershipSeconds (7 here)");

        Tick(map, TimeSpan.FromSeconds(6));
        ground.OwnerName.Should().Be("Killer");
        Tick(map, TimeSpan.FromSeconds(1));
        ground.OwnerName.Should().BeNull();
        _connection.Received().Send(Arg.Is<ItemOwnership>(o => o.Vid == ground.Vid && o.Player == ""));

        await _player.PickupAsync(ground);
        _player.Inventory.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task PickedUpItem_CancelsItsTimers()
    {
        var map = NewMap();
        _player.Map = map;
        var before = _events.Count;
        map.AddGroundItem(new ItemInstance { ItemId = VNUM, Count = 1 }, 0, 0, 1, "Dropper");
        Tick(map, TimeSpan.Zero);
        _events.Count.Should().Be(before + 2, "a lifetime and an ownership timer per owned drop");

        await _player.PickupAsync(GroundItems(map).Single());
        Tick(map, TimeSpan.Zero);

        GroundItems(map).Should().BeEmpty();
        _events.Count.Should().Be(before);
    }

    [Fact]
    public async Task PartyMember_PicksUpTheOwnersItem_ItGoesToTheOwner()
    {
        var map = NewMap();
        _player.Map = map;
        using var friend = OtherPlayer(2, "Friend", map);
        var party = _services.GetRequiredService<IPartyManager>().Join(PLAYER_ID, "Dropper", 2, "Friend", out _)!;
        _player.SetParty(party);
        friend.SetParty(party);
        _world.GetPlayer("Dropper").Returns(_player);
        map.AddGroundItem(new ItemInstance { ItemId = VNUM, Count = 1 }, 0, 0, 1, "Dropper");
        Tick(map, TimeSpan.Zero);

        await friend.PickupAsync(GroundItems(map).Single());

        _player.Inventory.Items.Should().ContainSingle(i => i.ItemId == VNUM);
        friend.Inventory.Items.Should().BeEmpty();
        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().BeEmpty();
    }

    [Fact]
    public async Task PartyOwnerWithoutSpace_ThePickerKeepsIt()
    {
        // the picker gets the item this time, so it needs a row (a copy of the seeded player)
        var row = await _db.Players.AsNoTracking().SingleAsync(p => p.Id == PLAYER_ID, TestContext.Current.CancellationToken);
        row.Id = 2;
        row.Name = "Friend";
        _db.Players.Add(row);
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var map = NewMap();
        _player.Map = map;
        using var friend = OtherPlayer(2, "Friend", map);
        var party = _services.GetRequiredService<IPartyManager>().Join(PLAYER_ID, "Dropper", 2, "Friend", out _)!;
        _player.SetParty(party);
        friend.SetParty(party);
        _world.GetPlayer("Dropper").Returns(_player);
        for (var i = 0; i < 200 && await _player.Inventory.PlaceItemAsync(new ItemInstance { ItemId = 27002, Count = 1 }); i++)
        {
        }

        map.AddGroundItem(new ItemInstance { ItemId = VNUM, Count = 1 }, 0, 0, 1, "Dropper");
        Tick(map, TimeSpan.Zero);

        await friend.PickupAsync(GroundItems(map).Single());

        _player.Inventory.Items.Should().NotContain(i => i.ItemId == VNUM);
        friend.Inventory.Items.Should().ContainSingle(i => i.ItemId == VNUM);
    }

    [Fact]
    public async Task NotInTheOwnersParty_CannotPickUp()
    {
        var map = NewMap();
        using var stranger = OtherPlayer(2, "Stranger", map);
        _world.GetPlayer("Dropper").Returns(_player);
        map.AddGroundItem(new ItemInstance { ItemId = VNUM, Count = 1 }, 0, 0, 1, "Dropper");
        Tick(map, TimeSpan.Zero);

        await stranger.PickupAsync(GroundItems(map).Single());

        stranger.Inventory.Items.Should().BeEmpty();
        _player.Inventory.Items.Should().BeEmpty();
    }

    [Fact]
    public void Drops_AtMostFourPerSecond()
    {
        var map = NewMap();
        _player.Map = map;
        _player.SetPoint(EPoint.GOLD, 100);

        for (var i = 0; i < 10; i++) _player.DropGold(1);
        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().HaveCount(4);
        _player.GetPoint(EPoint.GOLD).Should().Be(96, "a refused drop keeps the gold");

        Tick(map, TimeSpan.FromSeconds(1));
        _player.DropGold(1);
        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().HaveCount(5);
    }

    // S1-37
    [Fact]
    public void ShopOpenTwice_OneVisitor()
    {
        var (shop, _) = OpenShopAtNpc();

        shop.Open(_player, 77);

        shop.Visitors.Should().ContainSingle();
    }

    // S1-37: lost connection, logout and warp all despawn the player through the map.
    [Fact]
    public void PlayerDespawn_LeavesShop()
    {
        var (shop, _) = OpenShopAtNpc();

        _player.OnDespawn();

        shop.Visitors.Should().BeEmpty();
        _player.Shop.Should().BeNull();
    }

    // S1-37
    [Fact]
    public void OpenOtherShop_LeavesPrevious()
    {
        var (first, _) = OpenShopAtNpc();
        var second = new Shop(_itemManager, NullLogger.Instance);

        second.Open(_player, 77);

        first.Visitors.Should().BeEmpty();
        second.Visitors.Should().ContainSingle();
    }

    // S1-37: Open/Close come from the connection threads.
    [Fact]
    public async Task ShopOpenCloseInParallel_NoVisitorLeft()
    {
        var (shop, _) = OpenShopAtNpc();
        shop.Close(_player);
        var players = Enumerable.Range(10, 8).Select(id =>
        {
            var p = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
                new PlayerData { Id = (uint)id, Name = $"P{id}", Empire = EEmpire.CHUNJO },
                Substitute.For<IGameConnection>());
            p.Map = _player.Map;
            return p;
        }).ToArray();

        await Task.WhenAll(players.Select(p => Task.Run(() =>
        {
            for (var i = 0; i < 500; i++)
            {
                shop.Open(p, 77);
                shop.Close(p);
            }
        }, TestContext.Current.CancellationToken)));

        shop.Visitors.Should().BeEmpty();
        foreach (var p in players) p.Dispose();
    }
}
