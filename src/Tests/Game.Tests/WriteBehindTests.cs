using System.Data.Common;
using AwesomeAssertions;
using Core.Persistence;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuantumCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;

#pragma warning disable CA5394 // seeded Random: deterministic test data
#pragma warning disable VSTHRD003 // awaits the queue's own loop
#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>
/// S1-03 / ADR-003: write-behind of items and players on a real SQLite database; the theories with a
/// <see cref="DatabaseProvider"/> on MySQL and PostgreSQL too
/// </summary>
public class WriteBehindTests(TestDatabases databases) : IAsyncLifetime
{
    private const uint VNUM = 27001;
    private readonly WriteFailures _writeFailures = new();
    private ServiceProvider _services = null!;
    private WriteBehindQueue _queue = null!;
    private AsyncServiceScope _scope;
    private GameDbContext _db = null!;
    private uint[] _players = [];

    public async ValueTask InitializeAsync()
    {
        var provider = TestDatabases.CurrentProvider;
        var connectionString = await databases.CreateAsync(provider); // once: options are built per scope
        _services = new ServiceCollection()
            .AddQuantumCoreTestLogger()
            .AddSingleton(Substitute.For<IHostEnvironment>())
            .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder().Build())
            .AddGameDatabase()
            .Configure<DatabaseOptions>(HostingOptions.MODE_GAME, opts =>
            {
                opts.ConnectionString = connectionString;
                opts.Provider = provider;
            })
            .AddSingleton<IInterceptor>(_writeFailures)
            .BuildServiceProvider();
        _queue = _services.GetRequiredService<WriteBehindQueue>();
        _scope = _services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<GameDbContext>();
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
        if (_services is null) return; // skipped before the database was built (no Docker)
        _queue.Dispose();
        await _db.DisposeAsync();
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    /// <summary>
    /// 10 000 random changes (new item, shop buy, trade, drop + pickup, destroy, gold) with the process killed half
    /// way: the database is exactly the state after the first <c>Committed</c> changes (no dupe, no half batch, no
    /// half shop deal), and no more than one batch is lost while the database keeps up with the game (the producer
    /// never gets a batch ahead).
    /// </summary>
    [Fact]
    public async Task KilledHalfWay_KeepsACommittedPrefix_LosesAtMostOneBatchAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var initialItems = await ItemsAsync();
        var initialPlayers = await _db.Players.AsNoTracking().SelectPlayerData().ToDictionaryAsync(x => x.Id, ct);
        var ops = RandomOps(initialItems, initialPlayers, 10_000);

        const int KILL_AT = 5_000;
        for (var i = 0; i < KILL_AT;)
        {
            while (_queue.Pending >= WriteBehindQueue.MAX_BATCH)
            {
                await Task.Delay(1, ct);
            }

            i += Apply(ops, i, _queue);
        }

        _queue.Dispose(); // the process dies
        await _queue.Loop;

        var committed = (int)_queue.Committed;
        committed.Should().BeGreaterThan(0);
        (KILL_AT - committed).Should().BeLessThanOrEqualTo(WriteBehindQueue.MAX_BATCH + 1);
        ops[committed - 1].JoinNext.Should().BeFalse("a shop deal (item and gold) is never split between batches");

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
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task TradeDropPickup_AcrossBatchesOrInOne_NeverTwoRowsAsync(DatabaseProvider provider)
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

    /// <summary>
    /// A write queued exactly when the consumer has just committed and goes back to wait (the idle edge) is written on
    /// its own, without a flush and without another write arriving to wake the queue up
    /// </summary>
    [Fact]
    public async Task EnqueueWhenTheQueueGoesIdle_IsNeverLeftWaitingForTheNextWriteAsync()
    {
        const int WRITES = 2_000;
        for (var i = 1; i <= WRITES; i++)
        {
            _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[i % 3], Count = 1 });
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (_queue.Committed < i) // the next write is queued the moment this one is seen committed
            {
                waited.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), $"write {i} was not committed (a lost wake-up)");
                await Task.Yield();
            }
        }

        _queue.Pending.Should().Be(0);
    }

    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task StopAsync_WritesEverythingQueuedAsync(DatabaseProvider provider)
    {
        for (var i = 0; i < 2_000; i++)
        {
            _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[i % 3], Count = 1 });
        }

        await _queue.StopAsync(TestContext.Current.CancellationToken);

        _queue.Committed.Should().Be(2_000);
        (await _db.Items.CountAsync(x => x.ItemId == VNUM, TestContext.Current.CancellationToken)).Should().Be(2_000);
    }

    [Fact] // S1-63: a write-behind that never drains fails the test that disposes it, instead of hanging it
    public async Task DisposeDrained_StuckQueue_FailsAfterTheTimeoutAsync()
    {
        _queue.RetryBaseDelay = TimeSpan.FromHours(1);
        _writeFailures.When(WriteFailures.Matches("INSERT", "Items"));
        _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[0], Count = 1 });

        var dispose = () => _services.DisposeDrainedAsync(TimeSpan.FromMilliseconds(200)).AsTask();

        await dispose.Should().ThrowAsync<TimeoutException>();
        _queue.Committed.Should().Be(0);
    }

    /// <summary>
    /// S1-123: the host's shutdown timeout after a <c>Dispose</c> (which cancels and disposes the kill switch) while a
    /// write is still running: <c>StopAsync</c> goes through its <see cref="ObjectDisposedException"/> catch and ends
    /// without throwing.
    /// </summary>
    [Fact]
    public async Task StopAsync_TimeoutAfterDispose_EndsWithoutThrowingAsync()
    {
        using var writing = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _writeFailures.When(_ =>
        {
            writing.Set();
            release.Wait(TimeSpan.FromSeconds(30)); // the write blocks, so the loop is still running
            return false;
        });
        _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[0], Count = 1 });
        writing.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken).Should().BeTrue("the write started");
        _queue.Dispose();
        using var timedOut = new CancellationTokenSource();
        await timedOut.CancelAsync();

        try
        {
            await _queue.Invoking(q => q.StopAsync(timedOut.Token)).Should().NotThrowAsync();
            _queue.Loop.IsCompleted.Should().BeFalse("the catch ran: the loop was still writing");
        }
        finally
        {
            _writeFailures.Stop();
            release.Set();
        }

        await _queue.Loop.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// A kill right after the start (a crash during startup, or the property test's crash): the consumer read the
    /// kill token only once its task ran, so a <c>Dispose</c> first made it throw <see cref="ObjectDisposedException"/>
    /// and the queued change never completed. Now the loop ends cleanly and the change is either committed (the row
    /// is there) or <see cref="WriteBehindStoppedException"/> (nothing written).
    /// </summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task KilledRightAfterTheStart_EndsCleanly_TheChangeIsCommittedOrStoppedAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var scopeFactory = _services.GetRequiredService<IServiceScopeFactory>();
        var logger = _services.GetRequiredService<ILogger<WriteBehindQueue>>();
        for (var i = 0; i < 50; i++) // the race needs no luck: a Dispose right after the constructor wins it
        {
            var queue = new WriteBehindQueue(scopeFactory, logger);
            var item = new ItemInstance { Id = Guid.NewGuid(), ItemId = VNUM, PlayerId = _players[0], Count = 1 };
            var save = queue.SaveItemCommittedAsync(item);
            queue.Dispose();

            await queue.Loop.WaitAsync(TimeSpan.FromSeconds(10), ct);
            // a kill fails every change it did not commit (a TimeoutException here: it was left pending)
            var error = await Record.ExceptionAsync(() => save.WaitAsync(TimeSpan.FromSeconds(10), ct));
            var written = await _db.Items.AnyAsync(x => x.Id == item.Id, ct);
            if (error is null)
            {
                written.Should().BeTrue();
            }
            else
            {
                error.Should().BeOfType<WriteBehindStoppedException>();
                written.Should().BeFalse("WriteBehindStoppedException means nothing was written");
            }
        }
    }

    /// <summary>
    /// ADR-003: a unit the database refuses while it answers goes to the dead letter after 5 attempts; the changes
    /// before and after it are committed, its player is reported (to disconnect) and its later saves are ignored.
    /// </summary>
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task PoisonUnit_IsDeadLettered_TheOthersAreCommittedAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        _queue.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
        // the poison: an insert of an item with count 13 (no other value written here is 13)
        var insertItem = WriteFailures.Matches("INSERT", "Items");
        _writeFailures.When(command => insertItem(command) &&
            command.Parameters.Cast<DbParameter>().Any(x => x.Value is byte and 13));
        var reported = new List<uint>();
        _queue.PlayerDeadLettered += (id, _) => reported.Add(id);
        var buyer = await _db.Players.AsNoTracking().SelectPlayerData().FirstAsync(x => x.Id == _players[1], ct);
        var goldBefore = buyer.Gold;
        var owned = new ItemInstance { ItemId = VNUM, PlayerId = _players[1], Count = 3 };
        await _queue.SaveItemCommittedAsync(owned);

        _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[0], Count = 1 });
        using (_queue.BeginUnit())
        {
            _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[1], Count = 13 });
            buyer.Gold = goldBefore + 500;
            _queue.SavePlayer(buyer);
        }

        // queued by the same session before the dead letter happens: discarded by the consumer, or the gold of a
        // refused sale comes in on top of the item that stayed (review of #39)
        buyer.Gold = goldBefore + 999;
        _queue.SavePlayer(buyer);
        var drop = _queue.DeleteItemCommittedAsync(owned.Id, _players[1]); // a drop: fails, nothing on the ground
        _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[2], Count = 2 });
        await _queue.FlushAsync();
        await drop.Awaiting(x => x).Should().ThrowAsync<InvalidOperationException>();

        (await ItemsAsync()).Values.Where(x => x.ItemId == VNUM).Select(x => (x.PlayerId, x.Count)).Should()
            .BeEquivalentTo([(_players[1], (byte)3), (_players[0], (byte)1), (_players[2], (byte)2)]);
        (await GoldAsync(_players[1])).Should().Be(goldBefore);
        _queue.DeadLettered.Should().Be(1);
        reported.Should().Equal(_players[1]);

        buyer.Gold = 7; // the rest of that session is not saved...
        _queue.SavePlayer(buyer);
        await _queue.FlushAsync();
        (await GoldAsync(_players[1])).Should().Be(goldBefore);

        _queue.ForgetDeadLetter(_players[1]); // ...until it is loaded again
        _queue.SavePlayer(buyer);
        await _queue.FlushAsync();
        (await GoldAsync(_players[1])).Should().Be(7);
    }

    // The skill row was copied without GrandMasterReads: a read only reached the database at the logout save
    [Fact]
    public async Task SaveSkill_CopiesEveryField_TheGrandMasterReadsAreWrittenWithoutALogoutAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var skill = new Skill
        {
            PlayerId = _players[0], SkillId = ESkill.LEADERSHIP, MasterType = ESkillMasterType.GRAND_MASTER,
            Level = ESkillLevel.GRAND_MASTER_G1, NextReadTime = 77, ReadsRequired = 4, GrandMasterReads = 9,
        };
        _queue.SaveSkill(skill);
        skill.GrandMasterReads = 10; // after the call: the queue holds a copy
        await _queue.FlushAsync();
        skill.GrandMasterReads = 11;
        _queue.SaveSkill(skill); // the row exists now: the update path

        await _queue.FlushAsync();

        var row = await _db.PlayerSkills.AsNoTracking().SingleAsync(x => x.PlayerId == _players[0], ct);
        (row.GrandMasterReads, row.NextReadTime, row.ReadsRequired, row.Level, row.MasterType).Should()
            .Be((11u, 77, 4u, (byte)ESkillLevel.GRAND_MASTER_G1, ESkillMasterType.GRAND_MASTER));
    }

    // Two changes of the same skill and of the same slot in one batch: the last one wins
    [Theory] // S1-43 follow-up: on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task SkillsAndQuickSlots_ChangedTwiceInARow_TheLastWinsAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var skill = new Skill { PlayerId = _players[0], SkillId = ESkill.LEADERSHIP, Level = ESkillLevel.NORMAL17 };
        var slots = new QuickSlotData?[8];
        Task last = Task.CompletedTask;
        for (var i = 1; i <= 20; i++)
        {
            skill.Level = (ESkillLevel)i;
            _queue.SaveSkill(skill);
            slots[0] = new QuickSlotData { Type = 1, Position = (byte)i };
            slots[7] = i == 20 ? null : new QuickSlotData { Type = 2, Position = (byte)i };
            last = _queue.SaveQuickSlotsCommittedAsync(_players[0], slots);
        }

        await last;

        (await _db.PlayerSkills.AsNoTracking().SingleAsync(x => x.PlayerId == _players[0], ct)).Level.Should().Be(20);
        (await _db.PlayerQuickSlots.AsNoTracking().Where(x => x.PlayerId == _players[0]).ToListAsync(ct))
            .Select(x => (x.Slot, x.Type, x.Value)).Should().Equal([((byte)0, (byte)1, (byte)20)]);
    }

    // Skills, quick bar and character queued in this order are written in this order: a refusal of the character
    // keeps what came before it, and the bar the database refuses leaves the character (queued before it) written
    [Fact]
    public async Task SkillsBarAndCharacter_AreWrittenInOrder_ARefusalKeepsWhatCameBeforeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        _queue.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
        var player = await _db.Players.AsNoTracking().SelectPlayerData().FirstAsync(x => x.Id == _players[0], ct);
        // the update of the character row, not the one that locks it for the session check
        var updatesPlayer = WriteFailures.Matches("UPDATE", "Players");
        _writeFailures.When(command => updatesPlayer(command) && !command.CommandText.Contains("SessionNumber"));
        _queue.SaveSkill(new Skill { PlayerId = _players[0], SkillId = ESkill.LEADERSHIP, Level = (ESkillLevel)5 });
        var bar = _queue.SaveQuickSlotsCommittedAsync(_players[0], [new QuickSlotData { Type = 1, Position = 3 }]);
        player.Gold = 1234;
        var character = _queue.SavePlayerCommittedAsync(player);

        await bar;
        await character.Awaiting(x => x).Should().ThrowAsync<DeadLetterException>();

        (await _db.PlayerSkills.AsNoTracking().SingleAsync(x => x.PlayerId == _players[0], ct)).Level.Should().Be(5);
        (await _db.PlayerQuickSlots.AsNoTracking().CountAsync(x => x.PlayerId == _players[0], ct)).Should().Be(1);
        (await GoldAsync(_players[0])).Should().NotBe(1234);
        _writeFailures.Stop();

        _queue.ForgetDeadLetter(_players[0]);
        _writeFailures.On("INSERT", "PlayerQuickSlots");
        player.Gold = 4321;
        var saved = _queue.SavePlayerCommittedAsync(player);
        var refused = _queue.SaveQuickSlotsCommittedAsync(_players[0], [new QuickSlotData { Type = 1, Position = 9 }]);
        await saved;
        await refused.Awaiting(x => x).Should().ThrowAsync<DeadLetterException>();

        (await GoldAsync(_players[0])).Should().Be(4321, "the character was written before the bar the database refused");
        (await _db.PlayerQuickSlots.AsNoTracking().SingleAsync(x => x.PlayerId == _players[0], ct)).Value
            .Should().Be(3, "the refused bar was rolled back: the saved one stays");
    }

    private Task<uint> GoldAsync(uint playerId) => _db.Players.AsNoTracking().Where(x => x.Id == playerId)
        .Select(x => x.Gold).SingleAsync(TestContext.Current.CancellationToken);

    private async Task<Dictionary<Guid, ItemInstance>> ItemsAsync() =>
        await _db.Items.AsNoTracking().SelectInstance().ToDictionaryAsync(x => x.Id, TestContext.Current.CancellationToken);

    /// <summary>One change; <paramref name="JoinNext"/>: it and the next one are one unit (a shop deal)</summary>
    private sealed record Op(ItemInstance? Item, bool Delete, PlayerData? Player, bool JoinNext = false);

    /// <summary>Applies the change at <paramref name="i"/> (with the next one if they are a unit); returns how many</summary>
    private static int Apply(List<Op> ops, int i, WriteBehindQueue queue)
    {
        if (!ops[i].JoinNext)
        {
            Apply(ops[i], queue);
            return 1;
        }

        using (queue.BeginUnit())
        {
            Apply(ops[i], queue);
            Apply(ops[i + 1], queue);
        }

        return 2;
    }

    private static void Apply(Op op, WriteBehindQueue queue)
    {
        if (op.Player is not null) queue.SavePlayer(op.Player);
        else if (op.Delete) queue.DeleteItem(op.Item!.Id, op.Item!.PlayerId);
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
                var shop = roll == 0; // bought: the item and the gold paid in one unit
                ops.Add(new Op(Copy(item), false, null, JoinNext: shop));
                if (shop)
                {
                    var buyer = players[item.PlayerId].Clone();
                    buyer.Gold = (uint)rng.Next(1_000_000);
                    ops.Add(new Op(null, false, buyer));
                }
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

        return ops; // may end one past count, so the last unit is whole
    }
}
