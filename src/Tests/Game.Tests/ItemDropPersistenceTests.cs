using AwesomeAssertions;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.World;
using QuantumCore.Caching;
using QuantumCore.Caching.InMemory;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.World.Entities;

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

    public ItemDropPersistenceTests()
    {
        var itemManager = Substitute.For<IItemManager, ILoadable>();
        itemManager.GetItem(Arg.Any<uint>()).Returns(call => new ItemData { Id = call.Arg<uint>(), Size = 1 });
        itemManager.CreateItem(Arg.Any<ItemData>(), Arg.Any<byte>())
            .Returns(call => new ItemInstance { ItemId = call.Arg<ItemData>().Id, Count = call.Arg<byte>() });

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
                })
                .Build())
            .AddKeyedSingleton<IRedisStore>(CacheStoreType.SHARED, new InMemoryRedisStore())
            .AddKeyedSingleton<IRedisStore>(CacheStoreType.SERVER, new InMemoryRedisStore())
            .Replace(new ServiceDescriptor(typeof(IItemManager), _ => itemManager, ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => Substitute.For<IExperienceManager>(),
                ServiceLifetime.Singleton))
            .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                ServiceLifetime.Singleton))
            .BuildServiceProvider();

        _scope = _services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<GameDbContext>();
        _player = ActivatorUtilities.CreateInstance<PlayerEntity>(_services,
            new PlayerData { Id = PLAYER_ID, Name = "Dropper", Empire = EEmpire.CHUNJO },
            Substitute.For<IGameConnection>());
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

    private async Task<Item[]> RowsAsync()
    {
        await _services.GetRequiredService<WriteBehindQueue>().FlushAsync(); // writes are write-behind
        return await _db.Items.AsNoTracking().Where(x => x.ItemId == VNUM).ToArrayAsync();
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
        var groundItem = Substitute.For<IGroundItem>();
        groundItem.Item.Returns(item);
        groundItem.Amount.Returns(5u);
        groundItem.OwnerName.Returns((string?)null);
        await _player.PickupAsync(groundItem);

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
}
