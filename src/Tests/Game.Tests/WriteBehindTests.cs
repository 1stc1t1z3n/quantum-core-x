using AwesomeAssertions;
using Core.Persistence;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;

#pragma warning disable CA5394 // seeded Random: deterministic test data
#pragma warning disable VSTHRD003 // awaits the queue's own loop

namespace Game.Tests;

/// <summary>S1-03 / ADR-003: write-behind of items and players on a real SQLite database</summary>
public class WriteBehindTests : IAsyncLifetime
{
    private const uint VNUM = 27001;
    private readonly ServiceProvider _services;
    private readonly WriteBehindQueue _queue;
    private readonly AsyncServiceScope _scope;
    private readonly GameDbContext _db;
    private uint[] _players = [];

    public WriteBehindTests()
    {
        var connectionString = $"Data Source={Guid.NewGuid()}.testdb;"; // once: options are built per scope
        _services = new ServiceCollection()
            .AddQuantumCoreTestLogger()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.ConnectionString = connectionString;
                opts.Provider = DatabaseProvider.SQLITE;
            })
            .BuildServiceProvider();
        _queue = _services.GetRequiredService<WriteBehindQueue>();
        _scope = _services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<GameDbContext>();
    }

    public async ValueTask InitializeAsync()
    {
        await _db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        var repository = _scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        for (var i = 0; i < 3; i++)
        {
            await repository.CreateAsync(new PlayerData { AccountId = Guid.NewGuid(), Name = $"Player{i}" });
        }

        _players = await _db.Players.Select(x => x.Id).ToArrayAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Dispose();
        await _db.DisposeAsync();
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    /// <summary>
    /// 10 000 random changes (new item, trade, drop + pickup, destroy, gold) with the process killed half way: the
    /// database is exactly the state after the first <c>Committed</c> changes (no dupe, no half batch), and no more
    /// than one batch is lost while the database keeps up with the game (the producer never gets a batch ahead).
    /// </summary>
    [Fact]
    public async Task KilledHalfWay_KeepsACommittedPrefix_LosesAtMostOneBatchAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var initialItems = await ItemsAsync();
        var initialPlayers = await _db.Players.AsNoTracking().SelectPlayerData().ToDictionaryAsync(x => x.Id, ct);
        var ops = RandomOps(initialItems, initialPlayers, 10_000);

        const int KILL_AT = 5_000;
        for (var i = 0; i < KILL_AT; i++)
        {
            while (_queue.Pending >= WriteBehindQueue.MAX_BATCH)
            {
                await Task.Delay(1, ct);
            }

            Apply(ops[i], _queue);
        }

        _queue.Dispose(); // the process dies
        await _queue.Loop;

        var committed = (int)_queue.Committed;
        committed.Should().BeGreaterThan(0);
        (KILL_AT - committed).Should().BeLessThanOrEqualTo(WriteBehindQueue.MAX_BATCH);

        var expectedItems = new Dictionary<Guid, ItemInstance>(initialItems);
        var expectedGold = initialPlayers.ToDictionary(x => x.Key, x => x.Value.Gold);
        foreach (var op in ops.Take(committed))
        {
            if (op.Player is not null) expectedGold[op.Player.Id] = op.Player.Gold;
            else if (op.Delete) expectedItems.Remove(op.Item!.Id);
            else expectedItems[op.Item!.Id] = op.Item!;
        }

        (await ItemsAsync()).Values.Should().BeEquivalentTo(expectedItems.Values);
        (await _db.Players.AsNoTracking().ToDictionaryAsync(x => x.Id, x => x.Gold, ct))
            .Should().BeEquivalentTo(expectedGold);
    }

    /// <summary>The callers' paths (SetAsync, DestroyAsync), each step in its own batch, then all in one</summary>
    [Fact]
    public async Task TradeDropPickup_AcrossBatchesOrInOne_NeverTwoRowsAsync()
    {
        var cache = Substitute.For<ICacheManager>();
        var repository = _scope.ServiceProvider.GetRequiredService<IItemRepository>();
        foreach (var flushEachStep in new[] { true, false })
        {
            var item = new ItemInstance { ItemId = VNUM, Count = 5 };
            await item.SetAsync(cache, _players[0], WindowType.INVENTORY, 0, repository);
            await StepAsync(flushEachStep, _players[0]);

            await item.SetAsync(cache, _players[1], WindowType.INVENTORY, 3, repository); // trade
            await StepAsync(flushEachStep, _players[1]);
            var traded = item.Id;

            await item.DestroyAsync(cache, repository); // drop the whole stack, as PlayerEntity.DropItemAsync
            item.Id = Guid.Empty;
            await StepAsync(flushEachStep, null);

            await item.SetAsync(cache, _players[2], WindowType.INVENTORY, 0, repository); // pickup
            await StepAsync(true, _players[2]);
            item.Id.Should().NotBe(traded);

            await _db.Items.ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        }
    }

    private async Task StepAsync(bool flush, uint? owner)
    {
        if (!flush) return;
        await _queue.FlushAsync();
        var rows = (await ItemsAsync()).Values.Where(x => x.ItemId == VNUM).ToArray();
        if (owner is null) rows.Should().BeEmpty();
        else rows.Should().ContainSingle().Which.PlayerId.Should().Be(owner.Value);
    }

    [Fact]
    public async Task StopAsync_WritesEverythingQueuedAsync()
    {
        for (var i = 0; i < 2_000; i++)
        {
            _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[i % 3], Count = 1 });
        }

        await _queue.StopAsync(TestContext.Current.CancellationToken);

        _queue.Committed.Should().Be(2_000);
        (await _db.Items.CountAsync(x => x.ItemId == VNUM, TestContext.Current.CancellationToken)).Should().Be(2_000);
    }

    private async Task<Dictionary<Guid, ItemInstance>> ItemsAsync() =>
        await _db.Items.AsNoTracking().SelectInstance().ToDictionaryAsync(x => x.Id, TestContext.Current.CancellationToken);

    private sealed record Op(ItemInstance? Item, bool Delete, PlayerData? Player);

    private static void Apply(Op op, WriteBehindQueue queue)
    {
        if (op.Player is not null) queue.SavePlayer(op.Player);
        else if (op.Delete) queue.DeleteItem(op.Item!.Id);
        else queue.SaveItem(op.Item!);
    }

    private List<Op> RandomOps(Dictionary<Guid, ItemInstance> items, Dictionary<uint, PlayerData> players, int count)
    {
        var rng = new Random(30);
        var live = items.Keys.ToList();
        var ops = new List<Op>(count);
        ItemInstance Copy(ItemInstance x) => new()
        {
            Id = x.Id, PlayerId = x.PlayerId, ItemId = x.ItemId, Window = x.Window, Position = x.Position,
            Count = x.Count
        };
        var state = items.ToDictionary(x => x.Key, x => Copy(x.Value));
        uint Owner() => _players[rng.Next(_players.Length)];

        while (ops.Count < count)
        {
            var roll = rng.Next(10);
            if (live.Count == 0 || roll < 3) // new item (mob drop picked up, shop, ...)
            {
                var item = new ItemInstance
                {
                    Id = Guid.NewGuid(), ItemId = VNUM, PlayerId = Owner(), Window = WindowType.INVENTORY,
                    Position = (uint)rng.Next(90), Count = (byte)rng.Next(1, 200)
                };
                state[item.Id] = item;
                live.Add(item.Id);
                ops.Add(new Op(Copy(item), false, null));
            }
            else if (roll < 6) // trade or move: same instance, new owner/position
            {
                var item = state[live[rng.Next(live.Count)]];
                item.PlayerId = Owner();
                item.Position = (uint)rng.Next(90);
                ops.Add(new Op(Copy(item), false, null));
            }
            else if (roll < 8) // drop the stack and someone picks it up: the row goes, a new instance comes
            {
                var index = rng.Next(live.Count);
                var dropped = state[live[index]];
                state.Remove(dropped.Id);
                ops.Add(new Op(Copy(dropped), true, null));
                var picked = Copy(dropped);
                picked.Id = Guid.NewGuid();
                picked.PlayerId = Owner();
                state[picked.Id] = picked;
                live[index] = picked.Id;
                ops.Add(new Op(Copy(picked), false, null));
            }
            else if (roll < 9) // destroy
            {
                var index = rng.Next(live.Count);
                ops.Add(new Op(Copy(state[live[index]]), true, null));
                state.Remove(live[index]);
                live.RemoveAt(index);
            }
            else // gold changes
            {
                var player = players[Owner()].Clone();
                player.Gold = (uint)rng.Next(1_000_000);
                ops.Add(new Op(null, false, player));
            }
        }

        return ops.Take(count).ToList();
    }
}
