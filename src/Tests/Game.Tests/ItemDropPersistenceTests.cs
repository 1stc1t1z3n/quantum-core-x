using System.Net;
using AwesomeAssertions;
using Core.Persistence;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Party;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Shop;
using QuantumCore.Caching;
using QuantumCore.Caching.InMemory;
using QuantumCore.Extensions;
using QuantumCore.Game;
using QuantumCore.Game.Commands;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Core.Event;
using QuantumCore.Tests;

#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>
/// Drop/pickup against a real <see cref="ItemRepository"/> (SQLite) and an in-memory cache. The theories with a
/// <see cref="DatabaseProvider"/> run on MySQL and PostgreSQL too (<see cref="TestDatabases.CurrentProvider"/>).
/// </summary>
public partial class ItemDropPersistenceTests(TestDatabases databases) : IAsyncLifetime
{
    private const uint PLAYER_ID = 1;
    private const uint OTHER_PLAYER = 999; // needs a row: the queue refuses what is written for a character without one
    private const uint VNUM = 27001;
    private const uint WEAPON_A = 19;
    private const uint WEAPON_B = 29;
    private const uint STONE = 28030; // weapon stone, kind 3, 5 % penetration
    private const uint ADD_BONUS = 71085, CHANGE_BONUS = 71084; // USE_ADD_ATTRIBUTE, USE_CHANGE_ATTRIBUTE
    private const uint ADD_FIFTH = 70024, GREEN_ADD = 71152; // USE_ADD_ATTRIBUTE2; the add item up to level 40
    private const uint WEAPON_50 = 299; // a weapon for level 50
    private const uint BODY_COSTUME = 41001, SWORD_COSTUME = 42100; // F2-05
    private const uint TIMED_COSTUME = 41002, FIRST_USE_COSTUME = 41003; // F2-05: REAL_TIME 60 s, REAL_TIME_START_FIRST_USE 60 s
    private const uint BAD_QUICK_POTION = 27012, BAD_POTION = 27013; // negative values
    private const uint QUICK_POTION = 27011; // USE_POTION_NODELAY: 100 HP at once
    private const uint SASH = 85004; // F2-04, grade 4

    private ServiceProvider _services = null!;
    private AsyncServiceScope _scope;
    private GameDbContext _db = null!;
    private PlayerEntity _player = null!;
    private readonly IGameConnection _connection = Substitute.For<IGameConnection>();
    private readonly IItemManager _itemManager = CreateItemManager();
    private readonly WriteFailures _writeFailures = new();
    private readonly FlakyRedisStore _serverCache = new(new InMemoryRedisStore());
    private readonly IWorld _world = Substitute.For<IWorld>();
    private readonly FakeTimeProvider _time = new();
    private ServerClock _clock = null!;
    private EventSystem _events = null!;
    private uint _vid;

    private static IItemManager CreateItemManager()
    {
        var itemManager = Substitute.For<IItemManager, ILoadable>();
        itemManager.GetItem(Arg.Any<uint>()).Returns(call => call.Arg<uint>() switch
        {
            WEAPON_A or WEAPON_B => new ItemData
            {
                Id = call.Arg<uint>(), Size = 1, Type = (byte)EItemType.WEAPON, WearFlags = (uint)EWearFlags.WEAPON,
                Values = [0, 0, 0, 10, 20, 0],
            },
            STONE => new ItemData
            {
                Id = STONE, Size = 1, Type = (byte)EItemType.METIN, WearFlags = (uint)EWearFlags.WEAPON,
                Values = [0, 0, 0, 0, 0, 3],
                Applies = [new ItemApplyData { Type = (byte)EApplyType.PENETRATE_PCT, Value = 5 }],
            },
            BAD_QUICK_POTION or BAD_POTION => new ItemData
            {
                Id = call.Arg<uint>(), Size = 1, Type = (byte)EItemType.USE,
                Subtype = call.Arg<uint>() == BAD_POTION ? (byte)0 : (byte)11, Values = [-100, -100, 0, -50, -50, 0],
            },
            QUICK_POTION => new ItemData
            {
                Id = QUICK_POTION, Size = 1, Type = (byte)EItemType.USE, Subtype = 11, Values = [100, 0, 0, 0, 0, 0],
            },
            ADD_BONUS or CHANGE_BONUS or ADD_FIFTH or GREEN_ADD => new ItemData
            {
                Id = call.Arg<uint>(), Size = 1, Type = (byte)EItemType.USE,
                Subtype = call.Arg<uint>() switch { CHANGE_BONUS => 18, ADD_FIFTH => 22, _ => 19 },
            },
            WEAPON_50 => new ItemData
            {
                Id = WEAPON_50, Size = 1, Type = (byte)EItemType.WEAPON, WearFlags = (uint)EWearFlags.WEAPON,
                Limits = [new ItemLimitData { Type = (byte)ELimitType.LEVEL, Value = 50 }],
            },
            BODY_COSTUME or SWORD_COSTUME => new ItemData
            {
                Id = call.Arg<uint>(), Size = 1, Type = (byte)EItemType.COSTUME,
                Subtype = (byte)(call.Arg<uint>() == BODY_COSTUME ? 0 : 3), Values = [0, 0, 0, 0, 0, 0],
                Applies = [new ItemApplyData { Type = (byte)EApplyType.MAX_HP, Value = 100 }],
            },
            TIMED_COSTUME or FIRST_USE_COSTUME => new ItemData
            {
                Id = call.Arg<uint>(), Size = 1, Type = (byte)EItemType.COSTUME, Values = [0, 0, 0, 0, 0, 0],
                Limits =
                [
                    new ItemLimitData
                    {
                        Type = (byte)(call.Arg<uint>() == TIMED_COSTUME
                            ? ELimitType.REAL_TIME
                            : ELimitType.REAL_TIME_START_FIRST_USE),
                        Value = 60,
                    },
                ],
            },
            SASH => new ItemData
            {
                Id = SASH, Size = 1, Type = (byte)EItemType.COSTUME, Subtype = (byte)EItemSubtype.COSTUME_SASH,
                Values = [4, 0, 0, 0, 0, 0],
            },
            var id => new ItemData { Id = id, Size = 1 },
        });
        itemManager.CreateItem(Arg.Any<ItemData>(), Arg.Any<byte>())
            .Returns(call => new ItemInstance { ItemId = call.Arg<ItemData>().Id, Count = call.Arg<byte>() });
        return itemManager;
    }

    private void Build(DatabaseProvider provider, string connectionString)
    {
        var itemManager = _itemManager;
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
                    { "Database:Provider", provider.ToString() },
                    { "Database:ConnectionString", connectionString },
                    { "Game:Drops:OwnershipSeconds", "7" }, // not the default (30), to see it is read
                })
                .Build())
            .AddKeyedSingleton<IRedisStore>(CacheStoreType.SHARED, new InMemoryRedisStore())
            .AddKeyedSingleton<IRedisStore>(CacheStoreType.SERVER, _serverCache)
            .Replace(new ServiceDescriptor(typeof(IItemManager), _ => itemManager, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => Substitute.For<IExperienceManager>(),
                ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .AddSingleton<EventSystem>()
            .Replace(new ServiceDescriptor(typeof(IWorld), _ => _world, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(TimeProvider), _ => _time, ServiceLifetime.Singleton))
            .AddSingleton<IInterceptor>(_writeFailures)
            .AddSingleton<IInterceptor>(_commits)
            .BuildServiceProvider();
        _world.GenerateVid().Returns(_ => ++_vid);
        Warps.SaveOnDespawn(_world);
        _clock = new ServerClock(_time);
        _connection.Server.Clock.Returns(_clock); // the warp counts the play time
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
        var provider = TestDatabases.CurrentProvider;
        Build(provider, provider == DatabaseProvider.SQLITE
            ? "Data Source=item_drop.db"
            : await databases.CreateAsync(provider));
        await _db.Database.EnsureDeletedAsync();
        await _db.Database.EnsureCreatedAsync(); // seeds player 1 ("Admin"), the owner used here
        Queue.RetryBaseDelay = TimeSpan.FromMilliseconds(1); // the dead-letter tests go through 5 attempts
        Queue.AggregateWindow = TimeSpan.Zero; // the movement log writes its totals at once
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is null) return; // skipped before the database was built (no Docker)
        _player.Dispose();
        if (_other is not null) _other.Dispose();
        await _db.DisposeAsync();
        await _scope.DisposeAsync();
        await _services.DisposeDrainedAsync();
    }

    private async Task<ItemInstance> GiveStackAsync(byte count)
    {
        var item = new ItemInstance { ItemId = VNUM, Count = count };
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        return item;
    }

    private static GroundItem Ground(ItemInstance item, uint amount, int x = 0, string? owner = null) =>
        new(Substitute.For<IAnimationManager>(), 100, item, amount, owner) { PositionX = x };

    private WriteBehindQueue Queue => _services.GetRequiredService<WriteBehindQueue>();

    private async Task<Item[]> RowsAsync()
    {
        await Queue.FlushAsync(); // writes are write-behind
        return await _db.Items.AsNoTracking().Where(x => x.ItemId == VNUM).ToArrayAsync();
    }

    /// <summary>The gold in the database now, without waiting for the queue (what another core would load)</summary>
    private Task<uint> DbGoldNowAsync() =>
        _db.Players.AsNoTracking().Where(x => x.Id == PLAYER_ID).Select(x => x.Gold).SingleAsync();

    private async Task<uint> DbGoldAsync()
    {
        await Queue.FlushAsync();
        return await DbGoldNowAsync();
    }

    [Fact]
    public async Task Dispose_WhileTheLogoutSaveRuns_LeavesTheScopeToTheSaveAsync()
    {
        // CI "Tick failed" (SQLite Error 5 in PlayerEntity.Dispose ← Map.Update): Connection.Close runs
        // OnCloseAsync twice, so a second save of the despawned player was still using its DbContext on the
        // connection thread when the tick disposed the player's scope
        var ct = TestContext.Current.CancellationToken;
        var saving = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _serverCache.HoldSet = key =>
        {
            // the queue sets the character in the cache once it is committed: the save still holds the DbContext's lock
            if (key != $"player:{PLAYER_ID}") return Task.CompletedTask;
            saving.TrySetResult();
#pragma warning disable VSTHRD003 // the test completes it below
            return release.Task;
#pragma warning restore VSTHRD003
        };

        var save = _player.OnDespawnAsync(); // waits for the commit of the character, which waits in the cache
        await saving.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        _player.Dispose(); // what Map.Update does with a despawned player
        release.SetResult();

        await save; // before: ObjectDisposedException, the DbContext of the disposed scope
        _serverCache.HoldSet = null;
        await _player.OnDespawnAsync(); // after the dispose there is nothing left to save: returns, no exception
    }

    // The quick bar has no cache of its own any more: a refused write leaves the database bar, and login reads it
    [Fact]
    public async Task QuickBar_DatabaseRefusesTheSave_NextLoginHasTheDatabaseBar()
    {
        var ct = TestContext.Current.CancellationToken;
        await _player.QuickSlotBar.LoadAsync();
        _player.QuickSlotBar.Add(0, new QuickSlotData { Type = 1, Position = 3 });
        await _player.QuickSlotBar.PersistAsync();
        await FailOnAsync("INSERT PlayerQuickSlots");

        _player.QuickSlotBar.Add(1, new QuickSlotData { Type = 1, Position = 4 });
        var persist = () => _player.QuickSlotBar.PersistAsync();
        await persist.Should().ThrowAsync<DeadLetterException>();

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.QuickSlotBar.LoadAsync();
        again.QuickSlotBar.Slots[0].Should().BeEquivalentTo(new QuickSlotData { Type = 1, Position = 3 });
        again.QuickSlotBar.Slots[1].Should().BeNull("the database refused it");
    }

    // The bar was saved through the cache (removed first): with the cache down the change of the bar was lost
    [Fact]
    public async Task QuickBar_CacheDown_TheLogoutSavesTheBarAndTheGrandMasterReadsAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await _player.Skills.LoadAsync();
        _player.Skills.SetLevel(ESkill.LEADERSHIP, (ESkillLevel)7);
        ((Skill)_player.Skills[ESkill.LEADERSHIP]!).GrandMasterReads = 3;
        _player.QuickSlotBar.Add(2, new QuickSlotData { Type = 1, Position = 5 });
        _serverCache.FailSet = _ => true;
        _serverCache.FailDel = _ => true;

        await _player.OnDespawnAsync();

        _serverCache.FailSet = null;
        _serverCache.FailDel = null;
        await Queue.FlushAsync();
        (await _db.PlayerQuickSlots.AsNoTracking().SingleAsync(x => x.PlayerId == PLAYER_ID, ct))
            .Should().BeEquivalentTo(new { Slot = (byte)2, Type = (byte)1, Value = (byte)5 },
                o => o.Including(x => x.Slot).Including(x => x.Type).Including(x => x.Value));
        (await _db.PlayerSkills.AsNoTracking()
            .SingleAsync(x => x.PlayerId == PLAYER_ID && x.SkillId == (uint)ESkill.LEADERSHIP, ct))
            .GrandMasterReads.Should().Be(3);
    }

    [Fact]
    public async Task QuickBar_DatabaseRefusesTheSave_TheSkillsAndTheCharacterAreSavedAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        await _player.Skills.LoadAsync();
        _player.Skills.SetLevel(ESkill.LEADERSHIP, (ESkillLevel)7);
        _player.Player.Gold = 4321;
        _player.QuickSlotBar.Add(0, new QuickSlotData { Type = 1, Position = 3 });
        await FailOnAsync("INSERT PlayerQuickSlots");
        _world.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));

        // the warp goes on although the database refuses the bar (without _exiting the connection closes)
        _player.Teleport(500, 500);
        await Warps.DoneAsync(_player);

        _connection.DidNotReceive().Close(Arg.Any<bool>());
        _connection.Received(1).Send(Arg.Any<Warp>());
        (await DbGoldAsync()).Should().Be(4321);
        (await _db.PlayerSkills.AsNoTracking()
            .SingleAsync(x => x.PlayerId == PLAYER_ID && x.SkillId == (uint)ESkill.LEADERSHIP, ct)).Level.Should().Be(7);
    }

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
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task PickupSameItemFiveTimes_CreditsOnce(DatabaseProvider provider)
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
        await AddPlayerRowAsync(2, "Other");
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

        await new ClickNpcHandler(NullLogger<ClickNpcHandler>.Instance).ExecuteAsync(
            new GamePacketContext<ClickNpc>(new ClickNpc { Vid = 999 }, _connection),
            TestContext.Current.CancellationToken);

        _connection.DidNotReceive().Close(Arg.Any<bool>());
    }

    private (Shop Shop, IEntity Npc) OpenShopAtNpc(uint price = 10)
    {
        var npc = Substitute.For<IEntity>();
        npc.PositionX.Returns(100);
        _player.Map = Substitute.For<IMap>();
        npc.Map.Returns(_player.Map);
        _player.Map.GetEntity(77).Returns(npc);
        var shop = new Shop(_itemManager, NullLogger.Instance);
        shop.AddItem(VNUM, 1, price);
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

    // Economy review (#73): the NPC pays per unit sold, a fifth of shop_buy_price less 3% tax, like the original
    // (it paid shop_buy_price once for the whole stack). 10 x 100 = 1000, / 5 = 200, - 3% = 194.
    [Fact]
    public async Task ShopSellStack_PaysPerUnitLikeTheOriginal()
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 100 });
        var item = await GiveStackAsync(10);
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);

        await shop.SellAsync(_player, (byte)item.Position, 10);

        _player.GetPoint(EPoint.GOLD).Should().Be(1194);
        (await RowsAsync()).Should().BeEmpty();
        (await DbGoldAsync()).Should().Be(1194);
    }

    // The client sends the dragged count, which can be part of a stack: only that part is sold and paid.
    [Fact]
    public async Task ShopSellPartOfAStack_SellsAndPaysOnlyThatPart()
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 100 });
        var item = await GiveStackAsync(10);
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);

        await shop.SellAsync(_player, (byte)item.Position, 4);

        _player.GetPoint(EPoint.GOLD).Should().Be(1000 + 78); // 400 / 5 = 80, - 3% = 78
        item.Count.Should().Be(6);
        _player.Inventory.GetItem((ushort)item.Position).Should().BeSameAs(item);
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(6);
        (await DbGoldAsync()).Should().Be(1078);
    }

    // Review of #81: a partial sale the database refuses (dead letter) loses nothing: the row keeps the whole stack,
    // no gold, the player is disconnected and the cache does not hold the smaller stack for the next login.
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ShopSellPartOfAStack_DatabaseFails_KeepsTheStackAndGold(DatabaseProvider provider)
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 100 });
        var item = await GiveStackAsync(10);
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 100);
        (await DbGoldAsync()).Should().Be(100);
        await FailOnAsync(FAIL_UPDATE);

        await shop.SellAsync(_player, (byte)item.Position, 4);

        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(10);
        (await DbGoldAsync()).Should().Be(100);
        Queue.DeadLettered.Should().Be(1);
        _connection.Received().Close();
        (await _serverCache.ExistsAsync("item:" + item.Id)).Should().Be(0, "the next login reads the database");
    }

    // Review of #81: the same partial sale when the player was dead-lettered before, so the queue discards it
    // without touching the cache. Before, the smaller stack stayed cached and the next login loaded it (4 lost).
    [Fact]
    public async Task ShopSellPartOfAStack_Discarded_NextLoginHasTheWholeStack()
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 100 });
        var item = await GiveStackAsync(10);
        var (shop, _) = OpenShopAtNpc(price: 20); // not below what the NPC pays for one
        _player.SetPoint(EPoint.GOLD, 100);
        (await DbGoldAsync()).Should().Be(100);
        await FailOnAsync(FAIL_INSERT);
        await shop.BuyAsync(_player, 0, 1); // refused: the player is dead-lettered
        await Queue.FlushAsync();
        Queue.DeadLettered.Should().Be(1);
        await StopFailingAsync();

        await shop.SellAsync(_player, (byte)item.Position, 4); // discarded
        await Queue.FlushAsync();
        await _player.OnDespawnAsync();

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.LoadAsync();

        again.Inventory.Items.Should().ContainSingle(x => x.Id == item.Id).Which.Count.Should().Be(10);
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(10);
        (await DbGoldAsync()).Should().Be(100);
    }

    // Review of #81: inside the shop's write unit nothing is cached ahead of the commit. Here the player is
    // dead-lettered first, so the purchase is discarded: before, its item stayed in the cache with no row.
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ShopBuy_Discarded_LeavesNoItemInTheCache(DatabaseProvider provider)
    {
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        (await DbGoldAsync()).Should().Be(1000);
        await FailOnAsync(FAIL_INSERT);
        await shop.BuyAsync(_player, 0, 1);
        await Queue.FlushAsync();
        Queue.DeadLettered.Should().Be(1);
        await StopFailingAsync();

        await shop.BuyAsync(_player, 0, 1); // discarded: the player is dead-lettered
        await Queue.FlushAsync();

        (await RowsAsync()).Should().BeEmpty();
        foreach (var item in _player.Inventory.Items)
        {
            (await _serverCache.ExistsAsync("item:" + item.Id)).Should().Be(0);
        }
    }

    // Rule 3: a sale that would take the player to the original's GOLD_MAX (2,000,000,000) is refused.
    [Fact]
    public async Task ShopSell_AtTheGoldLimit_IsRefused()
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 100 });
        var item = await GiveStackAsync(10);
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1_999_999_900);

        await shop.SellAsync(_player, (byte)item.Position, 10);

        _player.GetPoint(EPoint.GOLD).Should().Be(1_999_999_900);
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(10);
    }

    [Theory]
    [InlineData(100u, 0u, 1, 20)] // 100 / 5, the tax rounds to 0
    [InlineData(100u, 0u, 200, 3880)] // 20000 / 5 = 4000, - 120
    [InlineData(10u, 1u << 3, 200, 4)] // COUNT_PER_1GOLD: 200 / 10 = 20, / 5 = 4
    [InlineData(0u, 1u << 3, 200, 39)] // COUNT_PER_1GOLD without a price: 1 gold each, 200 / 5 = 40, - 1
    [InlineData(uint.MaxValue, 0u, 200, 166_644_731_046L)] // no overflow (refused later by the gold limit)
    public void SellPrice_LikeTheOriginal(uint price, uint flags, byte count, long paid)
    {
        Shop.SellPrice(new ItemData { SellPrice = price, Flags = flags }, count).Should().Be(paid);
    }

    // S1-42: a database that fails in the middle of a sale or a purchase leaves item and gold as they were.
    private const string FAIL_DELETE = "DELETE Items";
    private const string FAIL_INSERT = "INSERT Items";

    private const string FAIL_UPDATE = "UPDATE Items";

    /// <summary>The database refuses this statement on this table from now on ("UPDATE Items"), on any provider</summary>
    private Task FailOnAsync(string failure)
    {
        var parts = failure.Split(' ');
        _writeFailures.On(parts[0], parts[1]);
        return Task.CompletedTask;
    }

    private Task StopFailingAsync()
    {
        _writeFailures.Stop();
        return Task.CompletedTask;
    }

    // S1-03: with write-behind the sale is one unit (item and gold); the database refuses it while it answers, so
    // after 5 attempts it is a dead letter: neither is written, the player is disconnected (reloads from the
    // database) and nothing more of this session is saved.
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ShopSell_DatabaseFails_KeepsItemAndGold(DatabaseProvider provider)
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 7 });
        var item = await GiveStackAsync(1);
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 100);
        (await DbGoldAsync()).Should().Be(100);
        await FailOnAsync(FAIL_DELETE);

        await shop.SellAsync(_player, (byte)item.Position);

        (await RowsAsync()).Should().ContainSingle(x => x.Id == item.Id);
        (await DbGoldAsync()).Should().Be(100);
        Queue.DeadLettered.Should().Be(1);
        _connection.Received().Close();

        // later saves of this session are not written: memory has the refused sale in it
        await StopFailingAsync();
        _player.SetPoint(EPoint.GOLD, 5000);
        (await DbGoldAsync()).Should().Be(100);
        (await RowsAsync()).Should().ContainSingle(x => x.Id == item.Id);
    }

    // Review of #39: the player logs in again while the old session still ends (despawn persist). The old session
    // has the refused sale in memory and saves nothing; the new one, loaded from the database, saves again.
    [Fact]
    public async Task DeadLettered_LoginAgainBeforeTheOldSessionEnds_OldSessionSavesNothing()
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 7 });
        var item = await GiveStackAsync(1);
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 100);
        (await DbGoldAsync()).Should().Be(100);
        await FailOnAsync(FAIL_DELETE);
        await shop.SellAsync(_player, (byte)item.Position);
        (await DbGoldAsync()).Should().Be(100);
        await StopFailingAsync();

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.LoadAsync();
        await _player.OnDespawnAsync(); // the old session ends after the new login

        (await DbGoldAsync()).Should().Be(100);
        (await RowsAsync()).Should().ContainSingle(x => x.Id == item.Id);
        again.Inventory.Items.Should().ContainSingle(x => x.Id == item.Id);

        again.SetPoint(EPoint.GOLD, 300);
        (await DbGoldAsync()).Should().Be(300);
    }

    /// <summary>What login loads</summary>
    private async Task<Guid[]> ReadItemsAsync()
    {
        var repository = _scope.ServiceProvider.GetRequiredService<IItemRepository>();
        return [.. (await repository.GetItemsForPlayerAsync(PLAYER_ID, WindowType.INVENTORY)).Select(x => x.Id)];
    }

    // A cached list of ids (removed in S1-79) once missed an item placed after it was built
    [Fact]
    public async Task ItemPlacedAfterAnEarlierRead_IsReadToo()
    {
        var first = await GiveStackAsync(1);
        (await ReadItemsAsync()).Should().Equal(first.Id);

        var second = await GiveStackAsync(2);

        (await ReadItemsAsync()).Should().BeEquivalentTo([first.Id, second.Id]);
    }

    // Review of #98: login loaded each item from its item:{id} entry, so an entry left behind (a crash between the
    // commit and the queue's cache write) won over the database
    [Fact]
    public async Task Login_StaleCacheEntry_LoadsTheDatabaseRow()
    {
        var item = await GiveStackAsync(3);
        await Queue.FlushAsync();
        await _serverCache.SetAsync("item:" + item.Id, new ItemInstance
        {
            Id = item.Id, PlayerId = PLAYER_ID, ItemId = VNUM, Window = item.Window, Position = item.Position, Count = 99
        });

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.Inventory.LoadAsync();

        again.Inventory.Items.Should().ContainSingle(x => x.Id == item.Id).Which.Count.Should().Be(3);
    }

    // The sale is one write unit: the delete is only committed at the end, and the database refused it
    [Fact]
    public async Task ShopSell_RefusedByTheDatabase_ItemIsStillRead()
    {
        _itemManager.GetItem(VNUM).Returns(new ItemData { Id = VNUM, Size = 1, SellPrice = 7 });
        var item = await GiveStackAsync(1);
        var kept = await GiveStackAsync(2);
        (await ReadItemsAsync()).Should().BeEquivalentTo([item.Id, kept.Id]);
        var (shop, _) = OpenShopAtNpc();
        await FailOnAsync(FAIL_DELETE);

        await shop.SellAsync(_player, (byte)item.Position);
        await Queue.FlushAsync(); // the unit is written when the sale ends

        Queue.DeadLettered.Should().Be(1);
        (await ReadItemsAsync()).Should().BeEquivalentTo([item.Id, kept.Id]);
    }

    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ShopBuy_DatabaseFails_KeepsGoldAndNoRow(DatabaseProvider provider)
    {
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        (await DbGoldAsync()).Should().Be(1000);
        await FailOnAsync(FAIL_INSERT);

        await shop.BuyAsync(_player, 0, 1);

        (await RowsAsync()).Should().BeEmpty();
        (await DbGoldAsync()).Should().Be(1000);
        Queue.DeadLettered.Should().Be(1);
        _connection.Received().Close();
    }

    // S1-03 (review of #39): the destination core loads the player from the database when the client reconnects,
    // so the warp commits what is queued first; else it loads the old gold (a dupe of what was dropped or paid).
    [Fact]
    public async Task DropGoldThenWarp_DestinationSeesTheGoldGone()
    {
        _world.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));
        _player.SetPoint(EPoint.GOLD, 100);
        (await DbGoldAsync()).Should().Be(100);

        await _player.DropGoldAsync(40);
        _player.Teleport(500, 500);
        await Warps.DoneAsync(_player);

        (await DbGoldNowAsync()).Should().Be(60);
    }

    [Fact]
    public async Task ShopBuyThenWarp_DestinationSeesTheGoldPaidAndTheItem()
    {
        _world.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        (await DbGoldAsync()).Should().Be(1000);

        await shop.BuyAsync(_player, 0, 1);
        _player.Teleport(500, 500);
        await Warps.DoneAsync(_player);

        (await DbGoldNowAsync()).Should().Be(990);
        (await _db.Items.AsNoTracking().Where(x => x.ItemId == VNUM).ToArrayAsync(TestContext.Current.CancellationToken)).Should().ContainSingle();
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

    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    /// <summary>Waits for the task, and says what it was waiting for when it does not come</summary>
    private static async Task WithinAsync(Task task, string what)
    {
        try
        {
            await task.WaitAsync(WaitLimit, TestContext.Current.CancellationToken);
        }
        catch (TimeoutException)
        {
            throw new TimeoutException($"Not done within {WaitLimit.TotalSeconds} s: {what}");
        }
    }

    private static GroundItem[] GroundItems(Map map) => [.. map.Entities.OfType<GroundItem>()];

    /// <summary>The character's row: the queue refuses what is written for a character that has none (deleted)</summary>
    private async Task AddPlayerRowAsync(uint id, string name)
    {
        _db.Players.Add(new Player
        {
            Id = id, AccountId = Guid.NewGuid(), Name = name, Empire = EEmpire.CHUNJO, CreatedAt = default,
            UpdatedAt = default, PlayerClass = 0, SkillGroup = 0, PlayTime = 0, Level = 1, Experience = 0,
            Gold = 0, St = 0, Ht = 0, Dx = 0, Iq = 0, PositionX = 0, PositionY = 0, Health = 1, Mana = 1,
            Stamina = 0, BodyPart = 0, HairPart = 0, GivenStatusPoints = 0, AvailableStatusPoints = 0,
            AvailableSkillPoints = 0
        });
        await _db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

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
    public async Task DroppedGold_DisappearsAfterTwoAndAHalfMinutes()
    {
        var map = NewMap();
        _player.Map = map;
        _player.SetPoint(EPoint.GOLD, 100);
        await _player.DropGoldAsync(10);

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

    // Like the original while the ownership lasts; the original's hand-over to the owner waits for S1-01.
    [Fact]
    public async Task PartyMemberOfTheOwner_PicksUpOnlyAfterTheOwnershipEnds()
    {
        var map = NewMap();
        await AddPlayerRowAsync(2, "Friend");
        using var friend = OtherPlayer(2, "Friend", map);
        var party = _services.GetRequiredService<IPartyManager>().Join(PLAYER_ID, "Dropper", 2, "Friend", out _)!;
        _player.SetParty(party);
        friend.SetParty(party);
        _world.GetPlayer("Dropper").Returns(_player);
        map.AddGroundItem(new ItemInstance { ItemId = 1 }, 0, 0, 500, "Dropper");
        Tick(map, TimeSpan.Zero);
        var ground = GroundItems(map).Single();
        friend.SetPoint(EPoint.GOLD, 0);

        await friend.PickupAsync(ground);
        friend.GetPoint(EPoint.GOLD).Should().Be(0);
        _player.Inventory.Items.Should().BeEmpty();

        Tick(map, TimeSpan.FromSeconds(7)); // Game:Drops:OwnershipSeconds in this fixture
        await friend.PickupAsync(ground);
        friend.GetPoint(EPoint.GOLD).Should().Be(500);
    }

    [Fact]
    public void ClaimedByAPickup_IsNotDestroyed_UntilTheClaimIsReleased()
    {
        var map = NewMap();
        var before = _events.Count;
        map.AddGroundItem(new ItemInstance { ItemId = VNUM, Count = 1 }, 0, 0);
        Tick(map, TimeSpan.Zero);
        var ground = GroundItems(map).Single();
        ground.TryClaim().Should().BeTrue();

        Tick(map, TimeSpan.FromSeconds(300));
        GroundItems(map).Should().ContainSingle("a pickup in progress holds it");

        ground.ReleaseClaim(); // the pickup failed (no space)
        Tick(map, TimeSpan.FromSeconds(1));
        GroundItems(map).Should().BeEmpty();
        _events.Count.Should().Be(before);
    }

    [Fact]
    public void ClaimNeverReleased_DestroyedAfterTenRetries()
    {
        var map = NewMap();
        map.AddGroundItem(new ItemInstance { ItemId = VNUM, Count = 1 }, 0, 0);
        Tick(map, TimeSpan.Zero);
        GroundItems(map).Single().TryClaim().Should().BeTrue();

        Tick(map, TimeSpan.FromSeconds(300));
        for (var i = 1; i < 9; i++) Tick(map, TimeSpan.FromSeconds(1)); // 10 tries: at 300 s and 301-309 s
        GroundItems(map).Should().ContainSingle();
        Tick(map, TimeSpan.FromSeconds(1));
        GroundItems(map).Should().BeEmpty();
    }

    [Fact]
    public async Task Drops_AtMostFourPerSecond()
    {
        var map = NewMap();
        _player.Map = map;
        _player.SetPoint(EPoint.GOLD, 100);

        for (var i = 0; i < 10; i++) await _player.DropGoldAsync(1);
        Tick(map, TimeSpan.Zero);
        GroundItems(map).Should().HaveCount(4);
        _player.GetPoint(EPoint.GOLD).Should().Be(96, "a refused drop keeps the gold");

        Tick(map, TimeSpan.FromSeconds(1));
        await _player.DropGoldAsync(1);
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

    // S1-42 (review of #43): the database stored the item and only the cache write after it failed. The database
    // is what login loads, so the item is the player's and it is paid. The cache entry is written by the
    // write-behind queue after the commit (best effort), so the buy itself does not fail.
    [Fact]
    public async Task ShopBuy_CacheFailsAfterDatabase_ChargesAndKeepsItem()
    {
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        _serverCache.FailSet = key => key.StartsWith("item:", StringComparison.Ordinal);

        await shop.BuyAsync(_player, 0, 1);

        _player.GetPoint(EPoint.GOLD).Should().Be(990);
        var item = _player.Inventory.Items.Should().ContainSingle().Which;
        (await RowsAsync()).Should().ContainSingle().Which.Id.Should().Be(item.Id);
    }

    // Review of #95: BestEffortAsync took the ValueTask, so an exception thrown by the call itself, before there
    // was a task, escaped it and failed the batch the database had already committed
    [Fact]
    public async Task ShopBuy_CacheThrowsAtTheCallAfterTheCommit_KeepsTheBatchAsync()
    {
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        _serverCache.ThrowAtCall = true;
        _serverCache.FailSet = key => key.StartsWith("item:", StringComparison.Ordinal);

        await shop.BuyAsync(_player, 0, 1);

        (await RowsAsync()).Should().ContainSingle();
        Queue.DeadLettered.Should().Be(0);
        Queue.Pending.Should().Be(0);
    }

    // The cache step of the buy after the database is removing the item's entry: when that fails the buy throws,
    // and the item is still stored and paid
    [Fact]
    public async Task ShopBuy_CacheRemoveFailsAfterDatabase_ChargesAndKeepsItem()
    {
        var (shop, _) = OpenShopAtNpc();
        _player.SetPoint(EPoint.GOLD, 1000);
        _serverCache.FailDel = key => key.StartsWith("item:", StringComparison.Ordinal);

        var buy = () => shop.BuyAsync(_player, 0, 1);

        await buy.Should().ThrowAsync<InvalidOperationException>();
        _player.GetPoint(EPoint.GOLD).Should().Be(990);
        var item = _player.Inventory.Items.Should().ContainSingle().Which;
        (await RowsAsync()).Should().ContainSingle().Which.Id.Should().Be(item.Id);
    }

    // The pickup's row was refused (dead letter), so nothing was written: the item is still only on the ground
    // and must stay pickable (before, the claim stayed and the item was lost until it despawned).
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Pickup_RefusedByTheDatabase_ItemStaysPickable(DatabaseProvider provider)
    {
        var map = NewMap();
        _player.Map = map;
        var item = await GiveStackAsync(3);
        await _player.DropItemAsync(item, 3);
        Tick(map, TimeSpan.Zero);
        var ground = GroundItems(map).Should().ContainSingle().Which;
        await FailOnAsync(FAIL_INSERT);

        var pickup = () => _player.PickupAsync(ground);

        await pickup.Should().ThrowAsync<DeadLetterException>();
        ground.TryClaim().Should().BeTrue("the item was not written to anyone");
        (await RowsAsync()).Should().BeEmpty();
    }

    private const string FAIL_PLAYER_UPDATE = "UPDATE Players";

    // S1-62: the refused gold pickup put back the gold it read before the commit, so a gold change while the commit
    // was awaited (the tick, a sale on another thread until S1-01) was undone with it. Now only the picked up gold
    // goes back.
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GoldPickup_Refused_TakesBackOnlyThePickedUpGold(DatabaseProvider provider)
    {
        _player.Map = Substitute.For<IMap>();
        _player.SetPoint(EPoint.GOLD, 100);
        (await DbGoldAsync()).Should().Be(100);
        var ground = Ground(new ItemInstance { ItemId = 1 }, 1000);
        await FailOnAsync(FAIL_PLAYER_UPDATE);
        void GoldChangesMeanwhile(uint _, long __) => _player.SetPoint(EPoint.GOLD, _player.GetPoint(EPoint.GOLD) + 7);
        Queue.PlayerDeadLettered += GoldChangesMeanwhile; // runs before the pickup's commit fails
        try
        {
            var pickup = () => _player.PickupAsync(ground);

            await pickup.Should().ThrowAsync<DeadLetterException>();
        }
        finally
        {
            Queue.PlayerDeadLettered -= GoldChangesMeanwhile;
        }

        _player.GetPoint(EPoint.GOLD).Should().Be(107);
        ground.TryClaim().Should().BeTrue("the gold was written to nobody");
    }

    // S1-97: a queue already stopped (shutdown) wrote nothing, so the gold goes back to the ground, not only to the
    // memory of a player who is never saved again. Before, the claim stayed and the gold was added in memory.
    // (A queue that stops while the commit is awaited still keeps the claim: the row may be written, S1-62.)
    [Fact]
    public async Task GoldPickup_QueueAlreadyStopped_GoldStaysOnTheGround()
    {
        _player.Map = Substitute.For<IMap>();
        _player.SetPoint(EPoint.GOLD, 100);
        await Queue.FlushAsync();
        var ground = Ground(new ItemInstance { ItemId = 1 }, 1000);
        await Queue.StopAsync(TestContext.Current.CancellationToken);

        var pickup = () => _player.PickupAsync(ground);

        await pickup.Should().ThrowAsync<WriteBehindStoppedException>();
        _player.GetPoint(EPoint.GOLD).Should().Be(100);
        ground.TryClaim().Should().BeTrue("the gold was written to nobody");
        _player.Map.DidNotReceive().DespawnEntity(ground);
    }

    // S1-102 (was S1-62): a queue killed while the commit is awaited (shutdown timeout) fails only what it did not
    // commit, with WriteBehindStoppedException: the row was not written, so the gold or the item stays on the ground
    // for anyone. The trigger keeps the batch failing and the long delay keeps it retrying, so the queue is killed
    // with the pickup still waiting.
    [Fact]
    public async Task GoldPickup_QueueStoppedBeforeTheCommit_GoldStaysOnTheGround()
    {
        _player.Map = Substitute.For<IMap>();
        _player.SetPoint(EPoint.GOLD, 100);
        await Queue.FlushAsync();
        var ground = Ground(new ItemInstance { ItemId = 1 }, 1000);
        await StopWhileTheCommitIsAwaitedAsync(FAIL_PLAYER_UPDATE, () => _player.PickupAsync(ground));

        _player.GetPoint(EPoint.GOLD).Should().Be(100);
        ground.TryClaim().Should().BeTrue("the gold was written to nobody");
        _player.Map.DidNotReceive().DespawnEntity(ground);
    }

    [Fact]
    public async Task ItemPickup_QueueStoppedBeforeTheCommit_ItemStaysOnTheGround()
    {
        _player.Map = Substitute.For<IMap>();
        var ground = Ground(new ItemInstance { ItemId = VNUM, Count = 5 }, 5);
        await StopWhileTheCommitIsAwaitedAsync(FAIL_INSERT, () => _player.PickupAsync(ground));

        _player.Inventory.Items.Should().NotContain(x => x.ItemId == VNUM);
        ground.TryClaim().Should().BeTrue("the item was written to nobody");
    }

    private async Task StopWhileTheCommitIsAwaitedAsync(string trigger, Func<Task> pickup)
    {
        Queue.RetryBaseDelay = TimeSpan.FromHours(1);
        await FailOnAsync(trigger);
        var waiting = pickup(); // enqueued before its first await

        await Queue.StopAsync(new CancellationToken(canceled: true)); // the shutdown timeout: the queue is killed

#pragma warning disable VSTHRD003 // started above on purpose: it must be waiting when the queue stops
        var awaited = () => waiting;
#pragma warning restore VSTHRD003
        await awaited.Should().ThrowAsync<WriteBehindStoppedException>();
    }

    // S1-102: a batch the database refuses is written unit by unit. The drop's unit was committed alone, then the
    // queue was killed (shutdown timeout) while the next unit waited to be retried: the drop was told "stopped before
    // committed", put the whole stack back in memory and nothing went to the ground, while the database had the
    // smaller stack. The dropped part was lost. Now a unit is done as soon as it is committed, and only the units not
    // committed fail.
    [Fact]
    public async Task DropPartStack_CommittedAloneThenKilled_NothingLost()
    {
        var map = NewMap();
        _player.Map = map;
        await AddPlayerRowAsync(OTHER_PLAYER, "Other999");
        var item = await GiveStackAsync(5);
        await Queue.FlushAsync();
        Queue.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
        using var gate = new ManualResetEventSlim();
        var loopHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var retrying = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var isDelete = WriteFailures.Matches("DELETE", "Items");
        var deletes = 0;
        _writeFailures.When(command =>
        {
            if (!isDelete(command)) return false;
            switch (Interlocked.Increment(ref deletes))
            {
                case 1: // the first batch holds the loop, so the drop and the poison are read in one batch
                    loopHeld.SetResult();
                    gate.Wait(WaitLimit, TestContext.Current.CancellationToken);
                    return false;
                case 7: // 5 batch attempts, then the drop alone (committed), then the poison alone: wait for a kill
                    Queue.RetryBaseDelay = TimeSpan.FromHours(1);
                    retrying.SetResult();
                    return true;
                default:
                    return true;
            }
        });
        var holder = Queue.DeleteItemCommittedAsync(Guid.NewGuid(), OTHER_PLAYER);
        await WithinAsync(loopHeld.Task, "the first batch of deletes holds the loop");
        var drop = _player.DropItemAsync(item, 2); // queued before its first await
        var poison = Queue.DeleteItemCommittedAsync(Guid.NewGuid(), OTHER_PLAYER);
        gate.Set();
        await WithinAsync(holder, "the holder's delete is committed");
        await WithinAsync(retrying.Task, "the drop is committed and the poison waits to be retried");

        await Queue.StopAsync(new CancellationToken(canceled: true)); // the shutdown timeout: the queue is killed

#pragma warning disable VSTHRD003 // started above on purpose: they must be waiting when the queue stops
#pragma warning disable CA2025 // the drop is waited for, with a limit: the test fails when it does not come
        await WithinAsync(drop, "the drop is told it was committed");
        var refused = () => WithinAsync(poison, "the poison is refused when the queue stops");
#pragma warning restore VSTHRD003
#pragma warning restore CA2025
        await refused.Should().ThrowAsync<WriteBehindStoppedException>();
        Tick(map, TimeSpan.Zero);
        item.Count.Should().Be(3);
        GroundItems(map).Should().ContainSingle().Which.Item.Count.Should().Be(2);
        (await _db.Items.AsNoTracking().Where(x => x.Id == item.Id).Select(x => x.Count)
            .SingleAsync(TestContext.Current.CancellationToken)).Should().Be(3, "memory is the database");
    }

    // S1-97: the same for an item: not in the inventory, and free on the ground
    [Fact]
    public async Task ItemPickup_QueueAlreadyStopped_ItemStaysOnTheGround()
    {
        _player.Map = Substitute.For<IMap>();
        var ground = Ground(new ItemInstance { ItemId = VNUM, Count = 5 }, 5);
        await Queue.StopAsync(TestContext.Current.CancellationToken);

        var pickup = () => _player.PickupAsync(ground);

        await pickup.Should().ThrowAsync<WriteBehindStoppedException>();
        _player.Inventory.Items.Should().NotContain(x => x.ItemId == VNUM);
        ground.TryClaim().Should().BeTrue("the item was written to nobody");
        _player.Map.DidNotReceive().DespawnEntity(ground);
    }

    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task DropWholeStack_DatabaseFails_KeepsItem(DatabaseProvider provider)
    {
        var item = await GiveStackAsync(5);
        await FailOnAsync(FAIL_DELETE);

        var drop = () => _player.DropItemAsync(item, 5);

        await drop.Should().ThrowAsync<Exception>();
        _player.Inventory.Items.Should().Contain(item);
        (await RowsAsync()).Should().ContainSingle(x => x.Id == item.Id);
    }

    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task DropPartStack_DatabaseFails_KeepsCount(DatabaseProvider provider)
    {
        var item = await GiveStackAsync(5);
        await FailOnAsync(FAIL_UPDATE);

        var drop = () => _player.DropItemAsync(item, 2);

        await drop.Should().ThrowAsync<Exception>();
        item.Count.Should().Be(5);
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(5);
    }

    /// <summary>
    /// F2-01: the part of a stack dropped on the ground is a new instance, but the same item: it keeps the
    /// sockets and bonuses (as copies, so changing one does not change the other).
    /// </summary>
    [Fact]
    public async Task DropPartStack_TheGroundPartKeepsTheSocketsAndBonuses()
    {
        var map = NewMap();
        _player.Map = map;
        var item = WithBonuses(await GiveStackAsync(5));

        await _player.DropItemAsync(item, 2);
        Tick(map, TimeSpan.Zero);

        var part = GroundItems(map).Should().ContainSingle().Which.Item;
        part.Should().NotBeSameAs(item);
        part.Count.Should().Be(2);
        part.Sockets.Should().Equal(item.Sockets).And.NotBeSameAs(item.Sockets);
        part.Attributes.Should().Equal(item.Attributes).And.NotBeSameAs(item.Attributes);
    }

    private async Task<ItemInstance> GiveAsync(uint vnum)
    {
        var item = new ItemInstance { ItemId = vnum, Count = 1 };
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        return item;
    }

    private ItemUseHandler UseHandler => new(_itemManager, NullLogger<ItemUseHandler>.Instance,
        _services.GetRequiredService<IOptions<GameOptions>>());

    private Task UseAsync(ItemInstance item)
    {
        var (window, position) = _player.ToClientItemPosition(item.Window, item.Position);
        return UseHandler.ExecuteAsync(new GamePacketContext<ItemUse>(
            new ItemUse { Window = window, Position = position }, _connection));
    }

    private uint WeaponSlot => (uint)_player.Inventory.EquipmentWindow.GetWearPosition(_itemManager, WEAPON_A);

    private async Task<Item> RowAsync(ItemInstance item)
    {
        await Queue.FlushAsync();
        return await _db.Items.AsNoTracking().SingleAsync(x => x.Id == item.Id);
    }

    /// <summary>The client was last told that this slot holds this item (0: nothing)</summary>
    private void ClientShouldSee(uint slot, uint vnum)
    {
        var (window, position) = _player.ToClientItemPosition(WindowType.INVENTORY, slot);
        _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<SetItem>()
            .Last(x => x.Window == window && x.Position == position).ItemId.Should().Be(vnum);
    }

    /// <summary>Equipping a weapon the database refuses: back in the inventory slot, as the database has it</summary>
    [Fact]
    public async Task Equip_RefusedByTheDatabase_BackInTheInventory()
    {
        var weapon = await GiveAsync(WEAPON_A);
        var slot = weapon.Position;
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(weapon)).Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Weapon.Should().BeNull();
        _player.Inventory.GetItem((ushort)slot).Should().BeSameAs(weapon);
        _player.Inventory.Items.Should().Contain(weapon);
        weapon.Position.Should().Be(slot);
        (await RowAsync(weapon)).Position.Should().Be(slot);
        ClientShouldSee(slot, WEAPON_A);
        ClientShouldSee(WeaponSlot, 0);
    }

    /// <summary>A swap the database refuses: both weapons where they were, never both in one slot of the database</summary>
    [Fact]
    public async Task Swap_RefusedByTheDatabase_BothBackWhereTheyWere()
    {
        var worn = await GiveAsync(WEAPON_A);
        await UseAsync(worn);
        _player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(worn);
        var other = await GiveAsync(WEAPON_B);
        var slot = other.Position;
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(other)).Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(worn);
        _player.Inventory.GetItem((ushort)slot).Should().BeSameAs(other);
        (worn.Position, other.Position).Should().Be((WeaponSlot, slot));
        (await RowAsync(worn)).Position.Should().Be(WeaponSlot);
        (await RowAsync(other)).Position.Should().Be(slot);
        ClientShouldSee(WeaponSlot, WEAPON_A);
        ClientShouldSee(slot, WEAPON_B);
    }

    /// <summary>Dragging a weapon to its equipment slot when the database refuses: back in the inventory</summary>
    [Fact]
    public async Task MoveToEquipment_RefusedByTheDatabase_BackInTheInventory()
    {
        var weapon = await GiveAsync(WEAPON_A);
        var slot = weapon.Position;
        var (toWindow, toPosition) = _player.ToClientItemPosition(WindowType.INVENTORY, WeaponSlot);
        await FailOnAsync(FAIL_UPDATE);

        var move = () => new ItemMoveHandler(NullLogger<ItemMoveHandler>.Instance).ExecuteAsync(
            new GamePacketContext<ItemMove>(new ItemMove
            {
                FromWindow = WindowType.INVENTORY, FromPosition = (ushort)slot, ToWindow = toWindow,
                ToPosition = toPosition,
            }, _connection));
        await move.Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Weapon.Should().BeNull();
        _player.Inventory.GetItem((ushort)slot).Should().BeSameAs(weapon);
        (await RowAsync(weapon)).Position.Should().Be(slot);
        ClientShouldSee(slot, WEAPON_A);
        ClientShouldSee(WeaponSlot, 0);
    }

    /// <summary>
    /// S1-80: a GM gives an item while a move of the player waits for its commit, and the database refuses the move.
    /// The given item takes the first free slot, the one the move left, so the moved item cannot go back there:
    /// it still ends in memory (another free slot) and in the database (its old slot); the given one, queued after
    /// the refused move, in neither.
    /// </summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task GmGivesIntoTheSlotOfARefusedMove_MovedItemInMemoryAndDatabase_GivenOneInNeither(
        DatabaseProvider provider)
    {
        const uint given = VNUM + 1;
        var moved = await GiveAsync(VNUM);
        var from = moved.Position;
        await FailOnAsync(FAIL_UPDATE);

        var move = new ItemMoveHandler(NullLogger<ItemMoveHandler>.Instance).ExecuteAsync(
            new GamePacketContext<ItemMove>(new ItemMove
            {
                FromWindow = WindowType.INVENTORY, FromPosition = (ushort)from, ToWindow = WindowType.INVENTORY,
                ToPosition = (ushort)(from + 5),
            }, _connection), TestContext.Current.CancellationToken);
        _player.Inventory.GetItem((ushort)from).Should().BeNull("the move waits for its commit");
        // the given item is discarded after the refused move: that discard's cache cleanup waits until the move has
        // ended, so it is still in that slot when the move goes back (without this the order is up to the thread
        // pool). Only after the dead letter: a batch of both evicts before its transaction, and the move waits for it
        _serverCache.HoldDel = key => Queue.DeadLettered > 0 && key.StartsWith("item:", StringComparison.Ordinal) &&
                                      key != "item:" + moved.Id
            ? move
            : Task.CompletedTask;
        var give = new GiveItemCommand(_itemManager, _scope.ServiceProvider.GetRequiredService<IItemRepository>(),
                _world)
            .ExecuteAsync(new CommandContext<GiveCommandOptions>(_player, new GiveCommandOptions { ItemId = given }));

#pragma warning disable VSTHRD003 // both started above, on purpose one while the other waits
        await FluentActions.Awaiting(() => move).Should().ThrowAsync<DeadLetterException>();
        await FluentActions.Awaiting(() => give).Should().ThrowAsync<DeadLetterException>();
#pragma warning restore VSTHRD003
        _serverCache.HoldDel = null;

        _player.Inventory.Items.Should().ContainSingle().Which.Should().BeSameAs(moved);
        _player.Inventory.GetItem((ushort)moved.Position).Should().BeSameAs(moved);
        (await RowsAsync()).Should().ContainSingle().Which.Id.Should().Be(moved.Id);
        (await RowAsync(moved)).Position.Should().Be(from);
        (await _db.Items.AsNoTracking().AnyAsync(x => x.ItemId == given, TestContext.Current.CancellationToken))
            .Should().BeFalse();
        ClientShouldSee(moved.Position, VNUM);
        Queue.DeadLettered.Should().Be(1);
    }

    /// <summary>Taking a weapon off when the database refuses: still worn</summary>
    [Fact]
    public async Task Unequip_RefusedByTheDatabase_StillWorn()
    {
        var weapon = await GiveAsync(WEAPON_A);
        await UseAsync(weapon);
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(weapon)).Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(weapon);
        (await RowAsync(weapon)).Position.Should().Be(WeaponSlot);
        ClientShouldSee(WeaponSlot, WEAPON_A);
    }

    /// <summary>
    /// F2-02: the bonuses follow the equipment window (OnSlotChanged), so the undo of a refused write undoes them too
    /// </summary>
    [Fact]
    public async Task Equip_RefusedByTheDatabase_NoBonusLeft()
    {
        var weapon = await GiveBonusWeaponAsync();
        var bare = BonusPoints();
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(weapon)).Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Weapon.Should().BeNull();
        BonusPoints().Should().Be(bare);
    }

    /// <summary>F2-02: a refused unequip leaves the weapon worn, and its bonuses with it</summary>
    [Fact]
    public async Task Unequip_RefusedByTheDatabase_BonusesKept()
    {
        var weapon = await GiveBonusWeaponAsync();
        var bare = BonusPoints();
        await UseAsync(weapon);
        var worn = (10u, bare.MaxHp + 500);
        BonusPoints().Should().Be(worn);
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(weapon)).Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(weapon);
        BonusPoints().Should().Be(worn);
    }

    /// <summary>
    /// F2-05: a body costume the database refuses goes back to the inventory, and with it the look (the others are
    /// sent the body without it) and its bonus
    /// </summary>
    [Fact]
    public async Task EquipCostume_RefusedByTheDatabase_LookAndBonusBack()
    {
        var costume = await GiveAsync(BODY_COSTUME);
        var slot = costume.Position;
        var maxHp = _player.GetPoint(EPoint.MAX_HP);
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(costume)).Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Costume.Should().BeNull();
        _player.Inventory.GetItem((ushort)slot).Should().BeSameAs(costume);
        (await RowAsync(costume)).Position.Should().Be(slot);
        _player.Parts()[0].Should().Be(0);
        _player.Player.BodyPart.Should().Be(0);
        _player.GetPoint(EPoint.MAX_HP).Should().Be(maxHp);
        _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<CharacterUpdate>().Last().Parts[0]
            .Should().Be(0, "the last look sent is without the costume");
    }

    private long UnixNow => _time.GetUtcNow().ToUnixTimeSeconds();

#pragma warning disable VSTHRD003 // the delete the tick of this test started
    private Task ExpiryAsync() => _player.ExpiryInFlight;
#pragma warning restore VSTHRD003

    private Map Spawned()
    {
        var map = NewMap();
        _player.Map = map;
        map.SpawnEntity(_player);
        Tick(map, TimeSpan.Zero);
        return map;
    }

    /// <summary>
    /// F2-05: a REAL_TIME costume gets its end (socket 0) the first time the tick sees it. Past the end the tick
    /// deletes the row, and only once it is gone takes the costume off: the client and the others get the body back.
    /// </summary>
    [Fact]
    public async Task TimedCostume_Expires_RowFirstThenMemory()
    {
        var map = Spawned();
        var costume = await GiveAsync(TIMED_COSTUME);
        await UseAsync(costume);
        var slot = costume.Position;
        var end = (int)UnixNow + 60;

        Tick(map, TimeSpan.FromSeconds(1)); // the check runs once a second
        costume.Sockets[0].Should().Be(end + 1);
        (await RowAsync(costume)).Socket0.Should().Be(end + 1, "the end is saved");
        Tick(map, TimeSpan.FromSeconds(60));
        _player.Inventory.EquipmentWindow.Costume.Should().BeSameAs(costume, "its last second");

        Tick(map, TimeSpan.FromSeconds(1));
        await ExpiryAsync();
        (await RowsAsync()).Should().NotContain(x => x.Id == costume.Id);
        _player.Inventory.EquipmentWindow.Costume.Should().BeSameAs(costume, "memory follows in the tick");

        Tick(map, TimeSpan.Zero);
        _player.Inventory.EquipmentWindow.Costume.Should().BeNull();
        ClientShouldSee(slot, 0);
        _player.Parts()[0].Should().Be(0);
        _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<CharacterUpdate>().Last().Parts[0]
            .Should().Be(0, "the look is sent again without it");
    }

    /// <summary>F2-05: the database refuses the delete of an expired costume: it stays on, in memory as in the database</summary>
    [Fact]
    public async Task TimedCostume_DatabaseRefusesTheDelete_StaysOn()
    {
        var map = Spawned();
        var costume = await GiveAsync(TIMED_COSTUME);
        await UseAsync(costume);
        var slot = costume.Position;
        Tick(map, TimeSpan.FromSeconds(1));
        await Queue.FlushAsync();
        await FailOnAsync(FAIL_DELETE);

        Tick(map, TimeSpan.FromSeconds(61));
        await ExpiryAsync();
        Tick(map, TimeSpan.FromSeconds(1));

        _player.Inventory.EquipmentWindow.Costume.Should().BeSameAs(costume);
        (await RowAsync(costume)).Position.Should().Be(slot);
        ClientShouldSee(slot, TIMED_COSTUME);
        Queue.DeadLettered.Should().Be(1, "tried once, not again every second");
        _connection.Received().Close();
    }

    /// <summary>
    /// Review of #133: past its end, before the tick deletes it (or while the delete is in flight), the costume can't
    /// be moved, put on, dropped, sold or given a stone: none of them writes (a move would put the deleted row back),
    /// and the shop pays nothing
    /// </summary>
    [Fact]
    public async Task ExpiredCostume_MoveUseDropSellRefused_NothingWritten()
    {
        var costume = await GiveAsync(TIMED_COSTUME);
        var slot = costume.Position;
        costume.Sockets[0] = (int)UnixNow - 1;
        await Queue.FlushAsync();
        var (shop, _) = OpenShopAtNpc();
        var gold = _player.GetPoint(EPoint.GOLD);
        var committed = Queue.Committed;
        await FailOnAsync(FAIL_UPDATE); // a write would be refused, and counted as a dead letter

        var (window, position) = _player.ToClientItemPosition(costume.Window, costume.Position);
        await new ItemMoveHandler(NullLogger<ItemMoveHandler>.Instance).ExecuteAsync(new GamePacketContext<ItemMove>(
            new ItemMove { FromWindow = window, FromPosition = position, ToWindow = WindowType.INVENTORY, ToPosition = 40 },
            _connection), TestContext.Current.CancellationToken);
        await UseAsync(costume);
        await _player.DropItemAsync(costume, 1);
        await shop.SellAsync(_player, (byte)costume.Position);
        await Queue.FlushAsync();

        _player.Inventory.GetItem((ushort)slot).Should().BeSameAs(costume);
        _player.Inventory.EquipmentWindow.Costume.Should().BeNull();
        _player.GetPoint(EPoint.GOLD).Should().Be(gold);
        Queue.Committed.Should().Be(committed, "nothing was written");
        Queue.DeadLettered.Should().Be(0);
        (await RowAsync(costume)).Position.Should().Be(slot);
    }

    /// <summary>
    /// After #133: a quest takes the item given to it later, after its dialog (TakeItemAsync), and the item may expire
    /// meanwhile. Expired, it is not taken, whole or part: nothing is written, and the quest gives no reward (it rewards
    /// only a take that returns true).
    /// </summary>
    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    public async Task ExpiredItem_QuestTakeRefused_NothingWritten(byte count)
    {
        var item = new ItemInstance { ItemId = TIMED_COSTUME, Count = 3 };
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        var slot = item.Position;
        item.Sockets[0] = (int)UnixNow - 1;
        await Queue.FlushAsync();
        var committed = Queue.Committed;

        (await _player.TakeItemAsync(item, count)).Should().BeFalse();
        await Queue.FlushAsync();

        item.Count.Should().Be(3);
        _player.Inventory.GetItem((ushort)slot).Should().BeSameAs(item);
        Queue.Committed.Should().Be(committed, "nothing was written");
        (await RowAsync(item)).Count.Should().Be(3);
    }

    /// <summary>
    /// Review of #133: an item with REAL_TIME made before this change has socket 0 at 0 in the database (no end).
    /// After the login and a tick it is still there, in memory and in the database: its clock starts now, with the
    /// limit's duration (the original writes the end when the item is made; reading 0 as "ended" would destroy it).
    /// </summary>
    [Fact]
    public async Task OldTimedItem_NoEndInTheDatabase_ClockStartsOnLogin()
    {
        var old = await GiveAsync(TIMED_COSTUME);
        (await RowAsync(old)).Socket0.Should().Be(0);

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.LoadAsync();
        var map = NewMap();
        again.Map = map;
        map.SpawnEntity(again);
        var end = (int)UnixNow + 60;
        Tick(map, TimeSpan.Zero);
        Tick(map, TimeSpan.FromSeconds(1));

        var loaded = again.Inventory.Items.Should().ContainSingle(x => x.Id == old.Id).Which;
        loaded.Sockets[0].Should().BeInRange(end, end + 1);
        (await RowAsync(old)).Socket0.Should().Be(loaded.Sockets[0], "the end is written, not the item deleted");
        again.IsExpired(loaded).Should().BeFalse();
    }

    /// <summary>
    /// F2-05: a REAL_TIME_START_FIRST_USE costume keeps its time in the bag; the clock starts when it is first worn
    /// (socket 1) and then runs worn or not, as the original
    /// </summary>
    [Fact]
    public async Task FirstUseCostume_ClockStartsWhenFirstWorn()
    {
        var map = Spawned();
        var costume = await GiveAsync(FIRST_USE_COSTUME);
        Tick(map, TimeSpan.FromSeconds(1000));
        costume.Sockets.Should().Equal(0, 0, 0);

        await UseAsync(costume);
        var end = (int)UnixNow + 1 + 60;
        Tick(map, TimeSpan.FromSeconds(1));
        costume.Sockets.Should().Equal(end, 1, 0);
        var row = await RowAsync(costume);
        (row.Socket0, row.Socket1).Should().Be((end, 1));

        await UseAsync(costume); // off again: the clock keeps running
        var slot = costume.Position;
        slot.Should().BeLessThan((uint)_player.Inventory.Size);
        Tick(map, TimeSpan.FromSeconds(61));
        await ExpiryAsync();
        Tick(map, TimeSpan.Zero);

        _player.Inventory.Items.Should().NotContain(costume);
        (await RowsAsync()).Should().NotContain(x => x.Id == costume.Id);
        ClientShouldSee(slot, 0);
    }

    /// <summary>
    /// F2-04: a sash the database refuses to put on goes back to the inventory, and with it the look (the 5th part)
    /// and its share of the bonuses; once the database takes it, both come
    /// </summary>
    [Fact]
    public async Task EquipSash_RefusedByTheDatabase_LookAndBonusBack()
    {
        var sash = new ItemInstance { ItemId = SASH, Count = 1 };
        sash.Sockets[0] = 19;
        sash.Attributes[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 500);
        (await _player.Inventory.PlaceItemAsync(sash)).Should().BeTrue();
        var slot = sash.Position;
        var maxHp = _player.GetPoint(EPoint.MAX_HP);
        await FailOnAsync(FAIL_UPDATE);

        await FluentActions.Awaiting(() => UseAsync(sash)).Should().ThrowAsync<DeadLetterException>();

        _player.Inventory.EquipmentWindow.Sash.Should().BeNull();
        _player.Inventory.GetItem((ushort)slot).Should().BeSameAs(sash);
        (await RowAsync(sash)).Position.Should().Be(slot);
        _player.Parts()[4].Should().Be(0);
        _player.GetPoint(EPoint.MAX_HP).Should().Be(maxHp);
        _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<CharacterUpdate>().Last().Parts[4]
            .Should().Be(0, "the last look sent is without the sash");
    }

    /// <summary>F2-04: the character select reads the sash's look from the player row (SashPart), saved on logout</summary>
    [Fact]
    public async Task EquipSash_TheCharacterSelectShowsIt()
    {
        var sash = new ItemInstance { ItemId = SASH, Count = 1 };
        sash.Sockets[0] = 19;
        (await _player.Inventory.PlaceItemAsync(sash)).Should().BeTrue();
        var players = _scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        var account = (await _db.Players.AsNoTracking().SingleAsync(x => x.Id == PLAYER_ID, TestContext.Current.CancellationToken)).AccountId;

        (await players.GetPlayersAsync(account)).Single(x => x.Id == PLAYER_ID).ToCharacter().SashPart
            .Should().Be(0);

        await UseAsync(sash);
        await _player.OnDespawnAsync(); // the logout save
        await Queue.FlushAsync();

        (await players.GetPlayersAsync(account)).Single(x => x.Id == PLAYER_ID).ToCharacter().SashPart
            .Should().Be(1004);
    }

    /// <summary>The alignment (rank) is saved with the player, negative values too</summary>
    [Fact]
    public async Task Alignment_IsSavedOnLogout()
    {
        _player.AddAlignment(-123456 - _player.Alignment);

        await _player.OnDespawnAsync(); // the logout save
        await Queue.FlushAsync();

        var players = _scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        var account = (await _db.Players.AsNoTracking().SingleAsync(x => x.Id == PLAYER_ID,
            TestContext.Current.CancellationToken)).AccountId;
        (await players.GetPlayersAsync(account)).Single(x => x.Id == PLAYER_ID).Alignment.Should().Be(-123456);
    }

    [Fact]
    public async Task EquipSash_Written_LookAndBonus()
    {
        var sash = new ItemInstance { ItemId = SASH, Count = 1 };
        sash.Sockets[0] = 19;
        sash.Attributes[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 500);
        (await _player.Inventory.PlaceItemAsync(sash)).Should().BeTrue();
        var maxHp = _player.GetPoint(EPoint.MAX_HP);

        await UseAsync(sash);

        _player.Inventory.EquipmentWindow.Sash.Should().BeSameAs(sash);
        (await RowAsync(sash)).Position.Should().Be((uint)(_player.Inventory.Size + (long)EquipmentSlot.COSTUME_SASH));
        _player.Parts()[4].Should().Be(1004);
        _player.GetPoint(EPoint.MAX_HP).Should().Be(maxHp + 95);
    }

    /// <summary>
    /// F2-05: under a weapon costume the weapon can't be taken off, dragged out, dropped or destroyed; nothing is
    /// written. With the costume off it comes off.
    /// </summary>
    [Fact]
    public async Task WeaponUnderACostume_StaysOn_NothingWritten()
    {
        var weapon = await GiveAsync(WEAPON_A);
        await UseAsync(weapon);
        var costume = await GiveAsync(SWORD_COSTUME);
        await UseAsync(costume);
        _player.Inventory.EquipmentWindow.CostumeWeapon.Should().BeSameAs(costume);
        _player.Parts()[1].Should().Be((ushort)SWORD_COSTUME);
        await FailOnAsync(FAIL_UPDATE); // a write would throw

        await UseAsync(weapon);
        var (window, position) = _player.ToClientItemPosition(weapon.Window, weapon.Position);
        await new ItemMoveHandler(NullLogger<ItemMoveHandler>.Instance).ExecuteAsync(new GamePacketContext<ItemMove>(
            new ItemMove { FromWindow = window, FromPosition = position, ToWindow = WindowType.INVENTORY, ToPosition = 40 },
            _connection), TestContext.Current.CancellationToken);
        await _player.DropItemAsync(weapon, 1);
        await new ItemDestroyHandler().ExecuteAsync(new GamePacketContext<ItemDestroy>(
            new ItemDestroy { Window = window, Position = position }, _connection), TestContext.Current.CancellationToken);

        _player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(weapon);
        (await RowAsync(weapon)).Position.Should().Be(WeaponSlot);
        await StopFailingAsync();

        await UseAsync(costume);
        await UseAsync(weapon);
        _player.Inventory.EquipmentWindow.Weapon.Should().BeNull();
        _player.Parts()[1].Should().Be(0);
    }

    /// <summary>
    /// F2-02 review: the load puts the equipment on without OnSlotChanged; the bonuses of what is worn count from
    /// the login, with no slot change, and the player enters with the max HP and SP that include them
    /// </summary>
    [Fact]
    public async Task Login_WornItemBonuses_CountWithoutASlotChange()
    {
        var weapon = new ItemInstance { ItemId = WEAPON_A, Count = 1 };
        weapon.Attributes[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 500);
        weapon.Attributes[1] = new ItemAttribute((byte)EApplyType.CRITICAL_PCT, 10);
        weapon.Attributes[2] = new ItemAttribute((byte)EApplyType.MOV_SPEED, 10);
        weapon.Attributes[3] = new ItemAttribute((byte)EApplyType.ATTACK_SPEED, 20);
        (await _player.Inventory.PlaceItemAsync(weapon)).Should().BeTrue();
        await UseAsync(weapon);
        await Queue.FlushAsync();
        await _player.OnDespawnAsync();

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.LoadAsync();

        again.Inventory.EquipmentWindow.Weapon.Should().NotBeNull().And.Match<ItemInstance>(x => x.Id == weapon.Id);
        again.GetPoint(EPoint.MAX_HP).Should().Be(again.Player.MaxHp + 500);
        again.GetPoint(EPoint.CRITICAL_PERCENTAGE).Should().Be(10);
        again.GetPoint(EPoint.MOVE_SPEED).Should().Be(110, "100 + 10, as the original's points");
        again.GetPoint(EPoint.ATTACK_SPEED).Should().Be(120, "100 + 20");
        again.Health.Should().Be(again.GetPoint(EPoint.MAX_HP));
        again.Mana.Should().Be(again.GetPoint(EPoint.MAX_SP));
    }

    private async Task<(ItemInstance Stone, ItemInstance Weapon)> GiveStoneAndWeaponAsync(byte stones = 1)
    {
        var stone = new ItemInstance { ItemId = STONE, Count = stones };
        (await _player.Inventory.PlaceItemAsync(stone)).Should().BeTrue();
        var weapon = new ItemInstance { ItemId = WEAPON_A, Count = 1, Sockets = [1, 1, 0] };
        (await _player.Inventory.PlaceItemAsync(weapon)).Should().BeTrue();
        await Queue.FlushAsync();
        return (stone, weapon);
    }

    private Task UseOnAsync(ItemInstance source, ItemInstance target)
    {
        var (sourceWindow, sourcePosition) = _player.ToClientItemPosition(source.Window, source.Position);
        var (targetWindow, targetPosition) = _player.ToClientItemPosition(target.Window, target.Position);
        return new ItemUseToItemHandler(_itemManager, _services.GetRequiredService<ItemAttributeTables>()).ExecuteAsync(new GamePacketContext<ItemUseToItem>(
            new ItemUseToItem
            {
                SourceWindow = sourceWindow, SourcePosition = sourcePosition, TargetWindow = targetWindow,
                TargetPosition = targetPosition,
            }, _connection));
    }

    private static int[] Sockets(Item row) => [row.Socket0, row.Socket1, row.Socket2];

    private async Task<Item?> RowOrNullAsync(ItemInstance item)
    {
        await Queue.FlushAsync();
        return await _db.Items.AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.Id);
    }

    /// <summary>F2-17: roll 1..30 (30 %) the stone holds: in the first open socket, the stone used up, in the database</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(30)]
    public async Task Stone_Holds_InTheFirstOpenSocket(int roll)
    {
        var (stone, weapon) = await GiveStoneAndWeaponAsync();
        _player.RollInclusive = (_, _) => roll;

        await UseOnAsync(stone, weapon);

        weapon.Sockets.Should().Equal((int)STONE, 1, 0);
        _player.Inventory.Items.Should().NotContain(stone);
        (await RowOrNullAsync(stone)).Should().BeNull();
        Sockets(await RowAsync(weapon)).Should().Equal((int)STONE, 1, 0);
        ClientShouldSee(weapon.Position, WEAPON_A);
    }

    /// <summary>F2-17: roll 31..100 the stone breaks: the socket holds a broken stone (28960), the stone is used up</summary>
    [Fact]
    public async Task Stone_Breaks_BrokenStoneInTheSocket()
    {
        var (stone, weapon) = await GiveStoneAndWeaponAsync();
        _player.RollInclusive = (_, _) => 31;

        await UseOnAsync(stone, weapon);

        weapon.Sockets.Should().Equal(28960, 1, 0);
        (await RowOrNullAsync(stone)).Should().BeNull();
        Sockets(await RowAsync(weapon)).Should().Equal(28960, 1, 0);
    }

    /// <summary>F2-17: from a stack only one stone is used (the original removes the whole item: stones never stack there)</summary>
    [Fact]
    public async Task StoneFromAStack_OneUsed()
    {
        var (stone, weapon) = await GiveStoneAndWeaponAsync(stones: 3);
        _player.RollInclusive = (_, _) => 1;

        await UseOnAsync(stone, weapon);

        stone.Count.Should().Be(2);
        (await RowAsync(stone)).Count.Should().Be(2);
        Sockets(await RowAsync(weapon)).Should().Equal((int)STONE, 1, 0);
    }

    /// <summary>F2-17: the database refuses the unit: the stone is still there and the socket still open, in memory and in the database</summary>
    [Theory]
    [InlineData(FAIL_UPDATE, 1)]
    [InlineData(FAIL_DELETE, 1)]
    [InlineData(FAIL_UPDATE, 3)]
    public async Task Stone_RefusedByTheDatabase_NothingLostNothingDuped(string trigger, byte stones)
    {
        var (stone, weapon) = await GiveStoneAndWeaponAsync(stones);
        _player.RollInclusive = (_, _) => 1;
        ArgumentNullException.ThrowIfNull(trigger);
        await FailOnAsync(trigger);

        await FluentActions.Awaiting(() => UseOnAsync(stone, weapon)).Should().ThrowAsync<DeadLetterException>();

        weapon.Sockets.Should().Equal(1, 1, 0);
        stone.Count.Should().Be(stones);
        _player.Inventory.GetItem((ushort)stone.Position).Should().BeSameAs(stone);
        await StopFailingAsync();
        Sockets(await RowAsync(weapon)).Should().Equal(1, 1, 0);
        (await RowAsync(stone)).Count.Should().Be(stones);
    }

    /// <summary>F2-17: a worn weapon takes no stone (the original's fix), and the stone stays</summary>
    [Fact]
    public async Task Stone_OnAWornWeapon_Refused()
    {
        var (stone, weapon) = await GiveStoneAndWeaponAsync();
        await UseAsync(weapon);
        _player.Inventory.EquipmentWindow.Weapon.Should().BeSameAs(weapon);

        await UseOnAsync(stone, weapon);

        weapon.Sockets.Should().Equal(1, 1, 0);
        _player.Inventory.GetItem((ushort)stone.Position).Should().BeSameAs(stone);
    }

    /// <summary>F2-17: a stone in a weapon counts once the weapon is worn (the F2-02 engine)</summary>
    [Fact]
    public async Task StoneInAWeapon_CountsWhenWorn()
    {
        var (stone, weapon) = await GiveStoneAndWeaponAsync();
        _player.RollInclusive = (_, _) => 1;
        await UseOnAsync(stone, weapon);

        await UseAsync(weapon);

        _player.GetPoint(EPoint.PENETRATE_PERCENTAGE).Should().Be(5);
    }

    // F2-17: five weapon bonuses in the table (critical first: 1/2/3/5/10 % by level), none of the weapon's own
    private async Task<(ItemInstance Scroll, ItemInstance Weapon)> GiveScrollAndWeaponAsync(uint scroll, byte count = 1,
        int bonuses = 1, uint weaponId = WEAPON_A)
    {
        _services.GetRequiredService<ItemAttributeTables>().Normal = ItemAttributeTables.Parse(string.Join('\n',
            "CRITICAL_PCT 10 1 2 3 5 10 5 0 0 0 0 0 0 0", "PENETRATE_PCT 10 1 2 3 5 10 5 0 0 0 0 0 0 0",
            "ATTACK_BONUS_HUMAN 10 1 2 3 5 10 5 0 0 0 0 0 0 0", "ATTACK_BONUS_ANIMAL 10 2 4 6 8 10 5 0 0 0 0 0 0 0",
            "ATTACK_BONUS_ORC 10 2 4 6 8 10 5 0 0 0 0 0 0 0"));
        var item = new ItemInstance { ItemId = scroll, Count = count };
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        var weapon = new ItemInstance { ItemId = weaponId, Count = 1 };
        for (var i = 0; i < bonuses; i++)
        {
            weapon.Attributes[i] = new ItemAttribute((byte)((int)EApplyType.MAX_HP + i), (short)(i == 0 ? 500 : 1));
        }

        (await _player.Inventory.PlaceItemAsync(weapon)).Should().BeTrue();
        await Queue.FlushAsync();
        return (item, weapon);
    }

    private static ItemAttribute[] Bonuses(Item row) =>
    [
        new(row.AttrType0, row.AttrValue0), new(row.AttrType1, row.AttrValue1), new(row.AttrType2, row.AttrValue2),
        new(row.AttrType3, row.AttrValue3), new(row.AttrType4, row.AttrValue4), new(row.AttrType5, row.AttrValue5),
        new(row.AttrType6, row.AttrValue6),
    ];

    /// <summary>
    /// F2-17: an add bonus item on a weapon with one bonus: 80 % (roll 1) it works, level 1-2 by the next roll
    /// (40/50/10: roll 41 is level 2, 2 % critical), the item used up, all in the database
    /// </summary>
    [Fact]
    public async Task AddBonus_Works_SecondBonusInTheDatabase()
    {
        var (scroll, weapon) = await GiveScrollAndWeaponAsync(ADD_BONUS);
        var rolls = new System.Collections.Generic.Queue<int>([1, 41, 1]);
        _player.RollInclusive = (_, _) => rolls.Dequeue();

        await UseOnAsync(scroll, weapon);

        var expected = new ItemAttribute[7];
        expected[0] = new ItemAttribute((byte)EApplyType.MAX_HP, 500);
        expected[1] = new ItemAttribute((byte)EApplyType.CRITICAL_PCT, 2);
        weapon.Attributes.Should().Equal(expected);
        Bonuses(await RowAsync(weapon)).Should().Equal(expected);
        (await RowOrNullAsync(scroll)).Should().BeNull();
        _player.Inventory.Items.Should().NotContain(scroll);
    }

    /// <summary>
    /// F2-17: the rules of the add and change items, as the original's UseItemEx: the add item works up to 4 bonuses at
    /// 100/80/60/50 %, the fifth only with the other item (30 %); a refused use keeps the item, a failed roll uses it;
    /// the change item needs a bonus to change and keeps their number; the green ones only up to level 40
    /// </summary>
    [Theory]
    [InlineData(ADD_BONUS, 0, 100, true, 1)]
    [InlineData(ADD_BONUS, 1, 80, true, 2)]
    [InlineData(ADD_BONUS, 1, 81, true, 1)]
    [InlineData(ADD_BONUS, 2, 60, true, 3)]
    [InlineData(ADD_BONUS, 2, 61, true, 2)]
    [InlineData(ADD_BONUS, 3, 50, true, 4)]
    [InlineData(ADD_BONUS, 3, 51, true, 3)]
    [InlineData(ADD_BONUS, 4, 1, false, 4)]
    [InlineData(ADD_FIFTH, 3, 1, false, 3)]
    [InlineData(ADD_FIFTH, 4, 30, true, 5)]
    [InlineData(ADD_FIFTH, 4, 31, true, 4)]
    [InlineData(ADD_FIFTH, 5, 1, false, 5)]
    [InlineData(CHANGE_BONUS, 0, 1, false, 0)]
    [InlineData(CHANGE_BONUS, 3, 1, true, 3)]
    [InlineData(CHANGE_BONUS, 5, 100, true, 5)]
    [InlineData(GREEN_ADD, 1, 1, true, 2)]
    public async Task BonusItem_AsTheOriginal(uint kind, int bonuses, int roll, bool usedUp, int after)
    {
        var (scroll, weapon) = await GiveScrollAndWeaponAsync(kind, bonuses: bonuses);
        _player.RollInclusive = (min, max) => Math.Clamp(roll, min, max);

        await UseOnAsync(scroll, weapon);

        ItemBonuses.Count(weapon.Attributes).Should().Be(after);
        weapon.Attributes[..after].Select(x => x.Type).Should().OnlyHaveUniqueItems();
        ItemBonuses.Count(Bonuses(await RowAsync(weapon))).Should().Be(after);
        ((await RowOrNullAsync(scroll)) is null).Should().Be(usedUp);
    }

    public enum Forged { OtherWindow, Position65535, TheSameItem }

    /// <summary>
    /// F2-17 (rule 3, review of #103): forged ItemUseToItem packets are refused and nothing changes, in memory, in the
    /// database or on the client: the used item from another window, a target at position 65535, the item used on
    /// itself; for a stone and for the add and change bonus items, with rolls that would all work
    /// </summary>
    [Theory]
    [InlineData(Forged.OtherWindow, STONE)]
    [InlineData(Forged.Position65535, STONE)]
    [InlineData(Forged.TheSameItem, STONE)]
    [InlineData(Forged.OtherWindow, ADD_BONUS)]
    [InlineData(Forged.Position65535, ADD_BONUS)]
    [InlineData(Forged.TheSameItem, ADD_BONUS)]
    [InlineData(Forged.OtherWindow, CHANGE_BONUS)]
    [InlineData(Forged.Position65535, CHANGE_BONUS)]
    [InlineData(Forged.TheSameItem, CHANGE_BONUS)]
    public async Task ForgedUseOnItem_Refused_NothingChanges(Forged forged, uint kind)
    {
        var (used, target) = kind == STONE ? await GiveStoneAndWeaponAsync() : await GiveScrollAndWeaponAsync(kind);
        var (sockets, bonuses) = ((int[])target.Sockets.Clone(), (ItemAttribute[])target.Attributes.Clone());
        _player.RollInclusive = (min, _) => min;
        var (usedWindow, usedPosition) = _player.ToClientItemPosition(used.Window, used.Position);
        var (targetWindow, targetPosition) = _player.ToClientItemPosition(target.Window, target.Position);
        var packet = new ItemUseToItem
        {
            SourceWindow = forged == Forged.OtherWindow ? WindowType.EQUIPMENT : usedWindow,
            SourcePosition = usedPosition, TargetWindow = targetWindow,
            TargetPosition = forged switch
            {
                Forged.Position65535 => ushort.MaxValue, Forged.TheSameItem => usedPosition, _ => targetPosition,
            },
        };
        _connection.ClearReceivedCalls();

        await new ItemUseToItemHandler(_itemManager, _services.GetRequiredService<ItemAttributeTables>())
            .ExecuteAsync(new GamePacketContext<ItemUseToItem>(packet, _connection), TestContext.Current.CancellationToken);

        target.Sockets.Should().Equal(sockets);
        target.Attributes.Should().Equal(bonuses);
        used.Count.Should().Be(1);
        _player.Inventory.GetItem((ushort)used.Position).Should().BeSameAs(used);
        _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<SetItem>().Should().BeEmpty();
        Sockets(await RowAsync(target)).Should().Equal(sockets);
        Bonuses(await RowAsync(target)).Should().Equal(bonuses);
        (await RowAsync(used)).Count.Should().Be(1);
    }

    /// <summary>F2-17: the green add item refuses a weapon for level 50, and stays</summary>
    [Fact]
    public async Task GreenAddItem_OnALevel50Weapon_Refused()
    {
        var (scroll, weapon) = await GiveScrollAndWeaponAsync(GREEN_ADD, weaponId: WEAPON_50);
        _player.RollInclusive = (min, _) => min;

        await UseOnAsync(scroll, weapon);

        ItemBonuses.Count(weapon.Attributes).Should().Be(1);
        (await RowAsync(scroll)).Count.Should().Be(1);
    }

    /// <summary>F2-17: roll 81 of 80 % fails: the item is used up all the same, the weapon unchanged</summary>
    [Fact]
    public async Task AddBonus_Fails_UsedUpNothingAdded()
    {
        var (scroll, weapon) = await GiveScrollAndWeaponAsync(ADD_BONUS, count: 2);
        _player.RollInclusive = (_, _) => 81;

        await UseOnAsync(scroll, weapon);

        weapon.Attributes[1].Should().Be(default(ItemAttribute));
        Bonuses(await RowAsync(weapon))[1].Should().Be(default(ItemAttribute));
        (await RowAsync(scroll)).Count.Should().Be(1);
    }

    /// <summary>
    /// F2-17: the database refuses the unit: no new bonus and the add or change item still there (memory and
    /// database), whichever row the database refuses
    /// </summary>
    [Theory]
    [InlineData(FAIL_UPDATE, ADD_BONUS, 1)]
    [InlineData(FAIL_DELETE, ADD_BONUS, 1)]
    [InlineData(FAIL_UPDATE, ADD_BONUS, 3)]
    [InlineData(FAIL_UPDATE, CHANGE_BONUS, 1)]
    [InlineData(FAIL_DELETE, CHANGE_BONUS, 1)]
    public async Task BonusItem_RefusedByTheDatabase_NoBonusItemKept(string trigger, uint kind, byte count)
    {
        var (scroll, weapon) = await GiveScrollAndWeaponAsync(kind, count);
        var before = (ItemAttribute[])weapon.Attributes.Clone();
        _player.RollInclusive = (min, _) => min;
        ArgumentNullException.ThrowIfNull(trigger);
        await FailOnAsync(trigger);

        await FluentActions.Awaiting(() => UseOnAsync(scroll, weapon)).Should().ThrowAsync<DeadLetterException>();

        weapon.Attributes.Should().Equal(before);
        scroll.Count.Should().Be(count);
        _player.Inventory.GetItem((ushort)scroll.Position).Should().BeSameAs(scroll);
        await StopFailingAsync();
        Bonuses(await RowAsync(weapon)).Should().Equal(before);
        (await RowAsync(scroll)).Count.Should().Be(count);
    }

    private async Task<ItemInstance> GiveBonusWeaponAsync()
    {
        var weapon = await GiveAsync(WEAPON_A);
        weapon.Attributes[0] = new ItemAttribute((byte)EApplyType.CRITICAL_PCT, 10);
        weapon.Attributes[1] = new ItemAttribute((byte)EApplyType.MAX_HP, 500);
        return weapon;
    }

    private (uint Critical, uint MaxHp) BonusPoints() =>
        (_player.GetPoint(EPoint.CRITICAL_PERCENTAGE), _player.GetPoint(EPoint.MAX_HP));

    private static ItemInstance WithBonuses(ItemInstance item)
    {
        item.Sockets = [28030, -1, 0x01020304];
        item.Attributes =
        [
            new ItemAttribute(1, 500), new ItemAttribute(53, -10), default, default, default, default,
            new ItemAttribute(0xFF, short.MinValue)
        ];
        return item;
    }

    /// <summary>
    /// F2-01: sockets and bonuses survive the database (write-behind, then a read from the rows) and reach the
    /// client in the <see cref="SetItem"/>; the cache gets them too, also through JSON (Redis).
    /// </summary>
    [Fact]
    public async Task ItemWithBonuses_SavedLoadedAndSent_KeepsSocketsAndBonuses()
    {
        var item = WithBonuses(await GiveStackAsync(1));
        var repository = _scope.ServiceProvider.GetRequiredService<IItemRepository>();
        await repository.SaveItemAsync(item);

        var row = (await RowsAsync()).Should().ContainSingle().Which;
        (row.Socket0, row.Socket1, row.Socket2).Should().Be((28030, -1, 0x01020304));
        (row.AttrType1, row.AttrValue1, row.AttrType6, row.AttrValue6).Should().Be(((byte)53, (short)-10, (byte)0xFF, short.MinValue));

        var loaded = await repository.GetItemAsync(item.Id);
        loaded.Should().NotBeNull();
        loaded.Sockets.Should().Equal(item.Sockets);
        loaded.Attributes.Should().Equal(item.Attributes);

        var cached = await _serverCache.GetAsync<ItemInstance>("item:" + item.Id);
        cached.Sockets.Should().Equal(item.Sockets);
        cached.Attributes.Should().Equal(item.Attributes);
        var json = System.Text.Json.JsonSerializer.Deserialize<ItemInstance>(
            System.Text.Json.JsonSerializer.Serialize(loaded))!;
        json.Attributes.Should().Equal(item.Attributes);

        SetItem? sent = null;
        _connection.When(x => x.Send(Arg.Any<SetItem>())).Do(call => sent = call.Arg<SetItem>());
        _player.SendItem(loaded);
        sent.Should().NotBeNull();
        var bytes = new QuantumCore.Networking.DefaultPacketSerializer().Serialize(sent);
        bytes.Should().HaveCount(51); // TPacketGCItemSet2
        bytes[18..30].Should().Equal(0x7E, 0x6D, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0x04, 0x03, 0x02, 0x01);
        bytes[30..51].Should().Equal(1, 0xF4, 0x01, 53, 0xF6, 0xFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0x00, 0x80);
    }

    /// <summary>The queue keeps what the item was when saved, not what it became later (the arrays are copied)</summary>
    [Fact]
    public async Task ItemWithBonuses_ChangedAfterTheSave_TheQueuedSaveKeepsTheOldBonuses()
    {
        var item = WithBonuses(await GiveStackAsync(1));
        Queue.SaveItem(item);
        item.Sockets[0] = 99;
        item.Attributes[0] = new ItemAttribute(2, 2);

        var row = (await RowsAsync()).Should().ContainSingle().Which;
        row.Socket0.Should().Be(28030);
        (row.AttrType0, row.AttrValue0).Should().Be(((byte)1, (short)500));
    }

    /// <summary>A malformed item is refused on the caller, never in a batch where it would poison the others</summary>
    [Fact]
    public async Task ItemWithTooFewSockets_RefusedOnSave()
    {
        var item = await GiveStackAsync(1);
        item.Sockets = new int[2];

        FluentActions.Invoking(() => Queue.SaveItem(item)).Should().Throw<ArgumentException>();
        Queue.DeadLettered.Should().Be(0);
    }

    /// <summary>A quest dialog on the real player: a [NEXT] page, or a choice, then the quest goes on</summary>
    public sealed class GiveQuest(QuestState state, IPlayerEntity player) : QuantumCore.Game.Quest.Quest(state, player)
    {
        public override void Init()
        {
        }

        public async Task<bool> TakeAfterNextAsync(ItemInstance item, byte count)
        {
            Text("Give it to me?");
            await NextAsync();
            return await Player.TakeItemAsync(item, count);
        }

        public Task<byte> AskAsync() => ChoiceAsync(false, "yes", "no");
    }

    [Fact]
    public async Task TakeItem_PartOfTheStack_LeavesTheRest()
    {
        var item = await GiveStackAsync(5);

        (await _player.TakeItemAsync(item, 2)).Should().BeTrue();

        _player.Inventory.Items.Should().ContainSingle().Which.Count.Should().Be(3);
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(3);
    }

    [Fact]
    public async Task TakeItem_WholeStack_RemovesIt()
    {
        var item = await GiveStackAsync(5);

        (await _player.TakeItemAsync(item, 5)).Should().BeTrue();

        _player.Inventory.Items.Should().BeEmpty();
        (await RowsAsync()).Should().BeEmpty();
    }

    // A quest takes part of a stack from a dead-lettered player: the save is dropped, so the cache must not get the
    // smaller stack either (it did, and the next login loaded it: a count the database never had)
    [Fact]
    public async Task TakeItem_PartOfTheStackAfterADeadLetter_NextLoginHasTheDatabaseCount()
    {
        var item = await GiveStackAsync(5);
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(5);
        await FailOnAsync(FAIL_UPDATE);
        Queue.SaveItem(item);
        await Queue.FlushAsync();
        Queue.DeadLettered.Should().Be(1);
        await StopFailingAsync();

        var quest = new GiveQuest(new QuestState(), _player);
        var taken = quest.TakeAfterNextAsync(item, 2);
        quest.Answer(254).Should().BeTrue();
        (await taken).Should().BeTrue();
        item.Count.Should().Be(3);

        using var again = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
        await again.Inventory.LoadAsync();
        again.Inventory.Items.Should().ContainSingle().Which.Count.Should().Be(5, "the database has 5");
        (await RowsAsync()).Should().ContainSingle().Which.Count.Should().Be(5);
    }

    // PR #79 review: the given item is checked again when the quest takes it, after the dialog's wait
    [Fact]
    public async Task TakeItem_DroppedWhileTheDialogWaited_TakesNothing()
    {
        var item = await GiveStackAsync(5);
        var kept = await GiveStackAsync(7);
        var quest = new GiveQuest(new QuestState(), _player);

        var taken = quest.TakeAfterNextAsync(item, 5);
        await _player.DropItemAsync(item, 5);
        quest.Answer(254).Should().BeTrue();

        (await taken).Should().BeFalse();
        _player.Inventory.Items.Should().ContainSingle().Which.Should().BeSameAs(kept);
        kept.Count.Should().Be(7);
    }

    [Fact]
    public async Task Death_DuringTheDialog_CancelsItAndTakesNothing()
    {
        var item = await GiveStackAsync(5);
        var quest = new GiveQuest(new QuestState(), _player);
        var taken = quest.TakeAfterNextAsync(item, 5);

        _player.Die();

        taken.IsCanceled.Should().BeTrue();
        _player.CurrentQuest.Should().BeNull();
        (await _player.TakeItemAsync(item, 1)).Should().BeFalse("a dead player hands over nothing");
        item.Count.Should().Be(5);
    }

    // PR #79 review: nobody can answer a dialog after logout (or a lost connection, or a warp)
    [Fact]
    public void Despawn_DuringAChoice_CancelsTheDialog()
    {
        var quest = new GiveQuest(new QuestState(), _player);
        var choice = quest.AskAsync();
        _player.CurrentQuest.Should().BeSameAs(quest);

        _player.OnDespawn();

        choice.IsCanceled.Should().BeTrue();
        _player.CurrentQuest.Should().BeNull();
    }

    /// <summary>
    /// The in-memory store, but <see cref="SetAsync"/> throws for the keys <see cref="FailSet"/> picks and waits for
    /// the task <see cref="HoldSet"/> returns (<see cref="DelAsync"/> likewise, with FailDel and HoldDel).
    /// </summary>
    private sealed class FlakyRedisStore(IRedisStore inner) : IRedisStore
    {
        public Func<string, bool>? FailSet { get; set; }
        public Func<string, bool>? FailDel { get; set; }
        public Func<string, Task>? HoldSet { get; set; }
        public Func<string, Task>? HoldDel { get; set; }

        /// <summary>FailSet throws at the call instead of returning a failed task, like a store that is not async</summary>
        public bool ThrowAtCall { get; set; }

        // Failed tasks by default, not exceptions thrown at the call: like RedisStore, whose methods are async
        public ValueTask<string> SetAsync(string key, object item) => FailSet?.Invoke(key) == true
            ? ThrowAtCall
                ? throw new InvalidOperationException("simulated cache failure at the call")
                : ValueTask.FromException<string>(new InvalidOperationException("simulated cache failure"))
            : HoldSet is { } hold
                ? HeldSetAsync(hold(key), key, item)
                : inner.SetAsync(key, item);

        private async ValueTask<string> HeldSetAsync(Task hold, string key, object item)
        {
#pragma warning disable VSTHRD003 // a task of the test that holds this set
            await hold;
#pragma warning restore VSTHRD003
            return await inner.SetAsync(key, item);
        }

        public IRedisListWrapper<T> CreateList<T>(string name) => inner.CreateList<T>(name);
        public ValueTask<long> DelAsync(string key) => FailDel?.Invoke(key) == true
            ? ValueTask.FromException<long>(new InvalidOperationException("simulated cache failure"))
            : HoldDel is { } hold
                ? HeldDelAsync(hold(key), key)
                : inner.DelAsync(key);

        private async ValueTask<long> HeldDelAsync(Task hold, string key)
        {
#pragma warning disable VSTHRD003 // a task of the test that holds this delete
            await hold;
#pragma warning restore VSTHRD003
            return await inner.DelAsync(key);
        }

        public ValueTask<T> GetAsync<T>(string key) => inner.GetAsync<T>(key);
        public ValueTask<long> ExistsAsync(string key) => inner.ExistsAsync(key);
        public ValueTask<long> ExpireAsync(string key, TimeSpan seconds) => inner.ExpireAsync(key, seconds);
        public ValueTask<bool> PingAsync() => inner.PingAsync();
        public ValueTask<long> PublishAsync(string key, object obj) => inner.PublishAsync(key, obj);
        public IRedisSubscriber Subscribe() => inner.Subscribe();
        public ValueTask<string[]> KeysAsync(string key) => inner.KeysAsync(key);
        public ValueTask<long> PersistAsync(string key) => inner.PersistAsync(key);
        public ValueTask<string> FlushAllAsync() => inner.FlushAllAsync();
        public ValueTask DelAllAsync(string pattern) => inner.DelAllAsync(pattern);
        public ValueTask<long> IncrAsync(string key) => inner.IncrAsync(key);
        public ValueTask<long> IncrAsync(string key, TimeSpan expiry) => inner.IncrAsync(key, expiry);
        public ValueTask<long> ExpireIfEqualsAsync(string key, object value, TimeSpan expiry) =>
            inner.ExpireIfEqualsAsync(key, value, expiry);
        public ValueTask<long> DelIfEqualsAsync(string key, object value) => inner.DelIfEqualsAsync(key, value);
        public ValueTask<long> DelIfEqualsAsync(string key, object value, string dependentKey, object dependentValue) =>
            inner.DelIfEqualsAsync(key, value, dependentKey, dependentValue);
        public ValueTask<string> SetAsync(string key, object item, TimeSpan expiry) => inner.SetAsync(key, item, expiry);
    }
}
