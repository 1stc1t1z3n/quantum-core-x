using System.Net;
using AwesomeAssertions;
using Core.Persistence;
using CsCheck;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Monsters;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.Caching;
using QuantumCore.Caching.InMemory;
using QuantumCore.Core.Event;
using QuantumCore.Extensions;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Skills;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.Services;
using QuantumCore.Game.World;
using QuantumCore.Game.World.Entities;
using QuantumCore.Tests;

#pragma warning disable VSTHRD003 // awaits the queue's own loop
#pragma warning disable CA2000 // sessions are replaced on warp, crash and dead letter, and disposed by hand
#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>
/// S1-48: property tests (CsCheck) of the write-behind queue (ADR-003) through the game's own code paths: random
/// sequences of buy, sell, drop, gold drop, pickup, move and warp, with crashes (and, in the second test, database
/// failures) in between, on a real SQLite database. The saved state has the affects too: a scroll (513) put on and
/// a skill book read during the wait using it up, each in one unit with its item.
/// <list type="bullet">
/// <item>Bought singles carry sockets and bonuses (F2-01), and <c>Enchant</c> changes them: the saved state
/// compares them too.</item>
/// <item>Every operation keeps the universe (gold and items in the inventory and on the ground) or, in the shop,
/// changes it by exactly the price and the item: nothing is created or lost in memory.</item>
/// <item>After a flush and on a warp the database is exactly the memory (0 losses).</item>
/// <item>After a crash or a dead letter the database is the memory as it was after some earlier operation, not
/// before the last flush (a prefix: 0 dupes, at most the tail lost); after a dead letter the ground also is as it
/// was then.</item>
/// <item>An operation the database refuses (dead letter) leaves memory as it was before it, checked at once, before
/// any relogin reads the database (bonuses, sockets, gold, slots and the ground).</item>
/// </list>
/// A failure prints the CsCheck seed and the smallest sequence found. Replay with <c>CsCheck_Seed=...</c>; run the
/// long mode (30 minutes, at the PC) with <c>QC_PROPERTY_LONG=1</c>.
/// </summary>
public sealed partial class WriteBehindPropertyTests : IAsyncLifetime
{
    private const uint PID = 1; // seeded by EnsureCreated
    private const uint SINGLE = 27001; // sold one by one: price 10, sell price 10
    private const uint STACK = 27002; // sold by 5: price 50, sell price 50 (the stack, whatever is left of it)
    private const uint STONE = 28030; // a weapon stone (F2-17), bought one by one at 20, never sold
    private const uint CHANGE_BONUS = 71084, ADD_BONUS = 71085; // the bonus items (F2-17), the same
    private const uint BOOK = 50401; // a Leadership skill book, sold by 5 at 50, never sold back
    private const uint NO_BOOK_DELAY = 71001; // USE_AFFECT: AFFECT_SKILL_NO_BOOK_DELAY (513) for 536870911 s
    private const uint NO_DEATH_PENALTY = 71004; // USE_AFFECT 511: nothing reads it yet
    private const uint STAT_RESET = 70014; // gives one /stat- (S2-06); the handler knows it by its vnum
    private const uint PRISM = 71113; // a chat item link uses one up; REAL_TIME here, to have expired ones too
    private const uint SOUL_STONE = 50513; // the grand master read (S1-111) uses one up
    private const uint GOLD_VNUM = 1;
    private const uint START_GOLD = 1_000;

    private static readonly bool LongRun = Environment.GetEnvironmentVariable("QC_PROPERTY_LONG") == "1";

    private readonly TestDatabases _databases;
    private DatabaseProvider _provider;
    private string _connectionString = null!;
    // the refused writes outlive a crash, like the triggers they replace (World.FailItemsAsync)
    private readonly WriteFailures _writeFailures = new();
    private readonly IItemManager _itemManager = Substitute.For<IItemManager, ILoadable>();
    private World? _world;
    private int _created; // gives every single its own sockets and bonuses

    private World CreateWorld() => World.Create(_provider, _connectionString, _itemManager, _writeFailures);

    public WriteBehindPropertyTests(TestDatabases databases)
    {
        _databases = databases;
        _itemManager.GetItem(Arg.Any<uint>()).Returns(call => call.Arg<uint>() switch
        {
            // a weapon, so it can also be worn (Equip)
            SINGLE => new ItemData
            {
                Id = SINGLE, Size = 1, SellPrice = 10, Type = (byte)EItemType.WEAPON, WearFlags = (uint)EWearFlags.WEAPON,
                Values = [0, 0, 0, 10, 20, 0]
            },
            STONE => new ItemData
            {
                Id = STONE, Size = 1, Type = (byte)EItemType.METIN, WearFlags = (uint)EWearFlags.WEAPON,
                AntiFlags = (uint)EAntiFlags.SELL, Values = [0, 0, 0, 0, 0, 3],
            },
            CHANGE_BONUS or ADD_BONUS => new ItemData
            {
                Id = call.Arg<uint>(), Size = 1, Type = (byte)EItemType.USE, AntiFlags = (uint)EAntiFlags.SELL,
                Subtype = call.Arg<uint>() == CHANGE_BONUS ? (byte)18 : (byte)19,
            },
            STACK => new ItemData { Id = STACK, Size = 1, SellPrice = 50 },
            BOOK => new ItemData
            {
                Id = BOOK, Size = 1, Type = (byte)EItemType.SKILLBOOK, AntiFlags = (uint)EAntiFlags.SELL,
                Values = [(int)ESkill.LEADERSHIP, 0, 0, 0, 0, 0],
            },
            NO_BOOK_DELAY => new ItemData
            {
                Id = NO_BOOK_DELAY, Size = 1, Type = (byte)EItemType.USE, Subtype = 8, AntiFlags = (uint)EAntiFlags.SELL,
                Values = [(int)PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY, 0, 0, 536870911, 0, 0],
            },
            NO_DEATH_PENALTY => new ItemData
            {
                Id = NO_DEATH_PENALTY, Size = 1, Type = (byte)EItemType.USE, Subtype = 8,
                AntiFlags = (uint)EAntiFlags.SELL, Values = [511, 0, 0, 536870911, 0, 0],
            },
            PRISM => new ItemData
            {
                Id = PRISM, Size = 1, AntiFlags = (uint)EAntiFlags.SELL,
                Limits = [new ItemLimitData { Type = (byte)ELimitType.REAL_TIME, Value = 86400 }],
            },
            var id => new ItemData { Id = id, Size = 1 },
        });
        _itemManager.CreateItem(Arg.Any<ItemData>(), Arg.Any<byte>()).Returns(call =>
        {
            var item = new ItemInstance { ItemId = call.Arg<ItemData>().Id, Count = call.Arg<byte>() };
            if (item.ItemId == SINGLE)
            {
                var n = (short)(++_created % 1_000);
                item.Sockets = [n, -n, 1]; // the last one open: a stone (Socket) can go in
                item.Attributes = [new ItemAttribute(1, n), new ItemAttribute(53, (short)-n), default, default, default,
                    default, default];
            }

            return item;
        });
    }

    public async ValueTask InitializeAsync()
    {
        _provider = TestDatabases.CurrentProvider;
        _connectionString = _provider == DatabaseProvider.SQLITE
            ? $"Data Source=props_{Guid.NewGuid():N}.db"
            : await _databases.CreateAsync(_provider);
        _world = CreateWorld();
        await using var scope = _world.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        await db.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_world is null) return;
        await _world.Queue.FlushAsync();
        await using (var scope = _world.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<GameDbContext>().Database.EnsureDeletedAsync();
        }

        await _world.DisposeAsync();
    }

    // Operations; indexes are taken modulo what there is, so a shrunk sequence stays valid
    private abstract record Op;
    private sealed record Buy(byte Position) : Op;
    private sealed record Sell(int Index, byte Count) : Op;
    private sealed record Drop(int Index, byte Count) : Op;
    private sealed record DropGold(uint Amount) : Op;
    private sealed record Pickup(int Index) : Op;
    private sealed record Move(int Index, ushort To) : Op;
    private sealed record Enchant(int Index, short Value) : Op;
    private sealed record Socket(int Stone, int Target) : Op; // a stone on a single (F2-17), worn ones refused
    private sealed record Bonus(int Item, int Target) : Op; // an add or change bonus item on a single (F2-17)
    private sealed record Equip(int Index) : Op; // use a single: put on, swap with the worn one, or take off // a bonus change (scroll), saved like the game saves
    private sealed record Take(int Index, byte Count) : Op; // a quest takes part or all of a stack
    private sealed record Destroy(int Index) : Op; // the client destroys an item, worn or in the bag (ItemDestroy)
    private sealed record Read(int Index) : Op; // a skill book: one of the stack used up, the read may fail
    private sealed record Scroll(int Index) : Op; // a USE_AFFECT scroll: used up and its affect (513) on, once
    private sealed record Warp : Op;
    private sealed record Flush : Op;
    private sealed record Crash : Op;
    private sealed record Shutdown(Op Then) : Op; // the queue drains and stops, then the player does Then: not written
    private sealed record DatabaseFails(int Operations) : Op;

    private static Gen<Op> GameOp => Gen.Frequency<Op>(
        (31, PlayerOp),
        (1, Gen.Const<Op>(new Warp())),
        (1, Gen.Const<Op>(new Flush())),
        (1, Gen.Const<Op>(new Crash())),
        (1, PlayerOp.Select(x => (Op)new Shutdown(x))));

    private static Gen<Op> PlayerOp => Gen.Frequency<Op>(
        (4, Gen.Byte[0, 6].Select(x => (Op)new Buy(x))),
        (3, Gen.Select(Gen.Int[0, 30], Gen.Byte[0, 6], (i, c) => (Op)new Sell(i, c))), // 0: all, 1-4: part, 5-6: all
        (3, Gen.Select(Gen.Int[0, 30], Gen.Byte[0, 5], (i, c) => (Op)new Drop(i, c))),
        (2, Gen.UInt[1, 40].Select(x => (Op)new DropGold(x))),
        (4, Gen.Int[0, 30].Select(x => (Op)new Pickup(x))),
        (3, Gen.Select(Gen.Int[0, 30], Gen.Int[0, 89], (i, t) => (Op)new Move(i, (ushort)t))),
        (2, Gen.Select(Gen.Int[0, 30], Gen.Int[-500, 500], (i, v) => (Op)new Enchant(i, (short)v))),
        (2, Gen.Int[0, 30].Select(x => (Op)new Equip(x))),
        (2, Gen.Select(Gen.Int[0, 30], Gen.Int[0, 30], (s, t) => (Op)new Socket(s, t))),
        (2, Gen.Select(Gen.Int[0, 30], Gen.Int[0, 30], (s, t) => (Op)new Bonus(s, t))),
        (2, Gen.Select(Gen.Int[0, 30], Gen.Byte[1, 5], (i, c) => (Op)new Take(i, c))),
        (1, Gen.Int[0, 30].Select(x => (Op)new Destroy(x))),
        (1, Gen.Int[0, 30].Select(x => (Op)new Read(x))),
        (1, Gen.Int[0, 30].Select(x => (Op)new Scroll(x))));

    private static Gen<Op> WithDatabaseFailures => Gen.Frequency<Op>(
        (12, GameOp),
        (1, Gen.Int[1, 6].Select(x => (Op)new DatabaseFails(x))));

    // What undoes itself in memory when the database refuses it (stones and bonus items, the gold drop, a whole take,
    // a destroy, a skill book), around short failures, from a bag with a single, a stone, both bonus items and five
    // books: the mix above refuses a stone or a bonus item about once in 200 samples
    private static readonly Op[] Bag = [new Buy(0), new Buy(2), new Buy(3), new Buy(4), new Buy(5), new Flush()];

    private static Gen<Op> RefusedInMemory => Gen.Frequency<Op>(
        (3, Gen.Const<Op>(new Buy(0))),
        (3, Gen.Byte[2, 5].Select(x => (Op)new Buy(x))),
        (3, Gen.Select(Gen.Int[0, 30], Gen.Int[0, 30], (s, t) => (Op)new Socket(s, t))),
        (3, Gen.Select(Gen.Int[0, 30], Gen.Int[0, 30], (i, t) => (Op)new Bonus(i, t))),
        (3, Gen.UInt[1, 40].Select(x => (Op)new DropGold(x))),
        (2, Gen.Select(Gen.Int[0, 30], Gen.Byte[1, 5], (i, c) => (Op)new Take(i, c))),
        (2, Gen.Int[0, 30].Select(x => (Op)new Destroy(x))),
        (1, Gen.Int[0, 30].Select(x => (Op)new Read(x))),
        (1, Gen.Const<Op>(new Buy(6))),
        (1, Gen.Int[0, 30].Select(x => (Op)new Scroll(x))),
        (1, Gen.Const<Op>(new Flush())),
        (3, Gen.Int[1, 3].Select(x => (Op)new DatabaseFails(x))));

    private static IEnumerable<ItemInstance> Worn(PlayerEntity player) =>
        player.Inventory.EquipmentWindow.Weapon is { } weapon ? [weapon] : [];

    private static string Print(Op[] ops) => string.Join(" ", ops.Select(x => x.ToString()));

    private static Task CheckAsync(Gen<Op> op, Func<Op[], Task> run, int length = 25, long iter = 200) =>
        op.Array[1, LongRun ? 100 : length].SampleAsync(run, writeLine: TestContext.Current.TestOutputHelper!.WriteLine,
            iter: LongRun ? 1_000_000 : iter, time: LongRun ? 1_800 : -1, threads: 1, print: Print);

    [Fact]
    public Task WithCrashes_NoLossNoDupe() => CheckAsync(GameOp, RunAsync);

    // S1-43 follow-up: also on MySQL and PostgreSQL, with fewer samples (each one is many round trips to a container)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public Task WithCrashesAndDatabaseFailures_NoLossNoDupe(DatabaseProvider provider) =>
        CheckAsync(WithDatabaseFailures, RunAsync,
        iter: provider == DatabaseProvider.SQLITE ? 200 : 20);

    [Fact]
    public Task RefusedOperations_MemoryAsBefore() => CheckAsync(RefusedInMemory,
        ops => RunAsync([.. Bag, .. ops]), length: 12, iter: 80);

    // S1-102: what the player does after the shutdown (the queue stopped) is refused or only in memory: never written
    [Fact]
    public Task AfterTheShutdown_MemoryAsBefore_NothingWritten() => CheckAsync(PlayerOp,
        ops => RunAsync([.. Bag, .. ops[..^1], new Shutdown(ops[^1])]), length: 10, iter: 80);

    // Found by the test above (seed 3ESc2SP-Q0g1, shrunk): the buy is refused (dead letter), and the gold drop
    // queued behind it put the gold on the ground anyway; the player came back with the old gold: a dupe.
    [Fact]
    public Task GoldDropBehindARefusedBuy_NothingOnTheGround() =>
        RunAsync([new DatabaseFails(3), new Buy(0), new DropGold(3)]);

    // The other side: the gold left the ground and the higher gold was discarded with the dead letter (a loss)
    [Fact]
    public Task GoldPickupBehindARefusedBuy_GoldStaysOnTheGround() =>
        RunAsync([new DropGold(5), new DatabaseFails(3), new Buy(0), new Pickup(0)]);

    // Found by the test above (seed apfxEmKlNji4): the refused pickup put the item back in the slot it was
    // dropped from, the inventory took that for a stored item and the claim was released: in the inventory and
    // on the ground at once
    [Fact]
    public Task PickupRefused_BackToTheSlotItWasDroppedFrom_OnlyOnTheGround() =>
        RunAsync([new Buy(0), new Drop(0, 0), new DatabaseFails(2), new Pickup(0), new Enchant(0, 156)]);

    // F2-01: an item with bonuses, changed and dropped while the database refuses, is dead-lettered like any
    // other: it comes back with the bonuses it had in the database, and nothing of it stays on the ground
    [Fact]
    public Task BonusItemChangedAndDroppedDuringARefusal_ComesBackAsSaved() =>
        RunAsync([new Buy(0), new Flush(), new DatabaseFails(4), new Enchant(0, 7), new Drop(0, 1), new Pickup(0)]);

    // The equipment undo: a swap the database refuses puts both weapons back, so memory is the database (the
    // session is still disconnected by the dead letter)
    [Fact]
    public Task SwapRefused_BothBack_MemoryIsTheDatabase() =>
        RunAsync([new Buy(0), new Buy(0), new Equip(0), new DatabaseFails(1), new Equip(1)], memoryIsTheDatabase: true);

    // Found by the test above (seed ca2eh6wcGcya, shrunk): after a dead letter the swap (Equip 7) is discarded,
    // but SetAsync had already cached both weapons at their new slots (a unit is cached before its commit). The
    // next login read the cache: memory had the swap the database never got.
    [Fact]
    public Task SwapDiscardedAfterADeadLetter_LoginReadsTheDatabase() =>
        RunAsync([new Pickup(26), new Enchant(20, -384), new DatabaseFails(2), new Move(30, 39), new Buy(0),
            new DatabaseFails(1), new Buy(1), new Buy(0), new Drop(4, 3), new Buy(0), new DropGold(25), new Equip(24),
            new DatabaseFails(6), new DatabaseFails(5), new Drop(13, 1), new Drop(14, 4), new Enchant(8, -172),
            new Enchant(1, -62), new Equip(7)]);

    // F2-17: a stone the database refuses to put in: the stone is still in the bag and the socket still open, in
    // memory too; with the database working the stone is in the socket and gone from the bag (counted either way)
    [Fact]
    public Task StoneRefused_BothBack_MemoryIsTheDatabase() =>
        RunAsync([new Buy(0), new Buy(2), new Flush(), new DatabaseFails(1), new Socket(0, 0)], memoryIsTheDatabase: true);

    // F2-17: an add or change bonus item the database refuses: the single keeps its bonuses and the item is still
    // in the bag, in memory too
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public Task BonusRefused_NoBonus_ItemKept_MemoryIsTheDatabase(byte item) =>
        RunAsync([new Buy(0), new Buy(item), new Flush(), new DatabaseFails(1), new Bonus(0, 0)],
            memoryIsTheDatabase: true);

    [Fact]
    public Task Stone_InTheSocket_NotInTheBag() => RunAsync([new Buy(0), new Buy(2), new Socket(0, 0), new Flush()]);

    // A quest takes part of a stack after a dead letter (the flush waits for it): the save is dropped, and the
    // smaller stack was cached anyway, so the next login loaded a count the database never had
    [Fact]
    public Task TakePartAfterADeadLetter_LoginReadsTheDatabase() =>
        RunAsync([new Buy(1), new Flush(), new DatabaseFails(3), new Buy(0), new Flush(), new Take(0, 2)]);

    // Found by the memory check above (a refused operation leaves memory as it was): a quest taking a whole item
    // the database refuses to delete took it out of the bag anyway; the row was still there
    [Fact]
    public Task TakeWholeRefused_ItemBack_MemoryIsTheDatabase() =>
        RunAsync([new Buy(0), new Flush(), new DatabaseFails(1), new Take(0, 1)], memoryIsTheDatabase: true);

    // The client destroys an item the database refuses to delete: it left the inventory anyway (the row was still
    // there, so it came back at the next login and its slot was free for another item meanwhile)
    [Fact]
    public Task DestroyRefused_ItemStays_MemoryIsTheDatabase() =>
        RunAsync([new Buy(0), new Flush(), new DatabaseFails(1), new Destroy(0)], memoryIsTheDatabase: true);

    // A skill book is one of a stack of five: reading used it up in memory only (the whole stack, and no write), so it
    // came back, all five, at the next login. Now one is used up and written: four after the warp (a new login).
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task SkillBook_OneOfFiveUsedUp_FourAfterTheRelog(DatabaseProvider provider)
    {
        await RunAsync([new Buy(5), new Flush(), new Read(0), new Warp()]);
        (await _world!.DatabaseStateAsync()).Should().Contain($"{BOOK}x4@");
    }

    private const string TwoLinks = "|Hitem:10|h[a]|h e |Hitem:11|h[b]|h";

    // Two links use up two prisms of the stack in one write, committed before the message goes; refused by the
    // database, none is used up (and the message is not sent: the refusal reaches the handler)
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChatLinks_UseUpPrisms_OrNoneWhenTheDatabaseRefuses(bool refused)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 8, 1);
        await world.Queue.FlushAsync();
        var prisms = player.Inventory.Items.Single(x => x.ItemId == PRISM);
        prisms.Sockets[0] = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600; // its end, a hour away
        if (refused) await world.FailItemsAsync(true);

        var pay = () => ChatTags.PayAsync(player, TwoLinks);

        if (refused) await pay.Should().ThrowAsync<DeadLetterException>();
        else (await pay()).Should().BeTrue();
        prisms.Count.Should().Be(refused ? (byte)3 : (byte)1);
        await world.FailItemsAsync(false);
        await world.Queue.FlushAsync();
        (await world.DatabaseStateAsync()).Should().Contain($"{PRISM}x{(refused ? 3 : 1)}@");
        player.Dispose();
    }

    // Two links paid by two stacks of one: both rows in one write unit, all or nothing. Refused whole, both stacks
    // stay; refused after the first statement (one write per stack used to commit the first stack alone, and the
    // message was not sent), never one of the two: memory and database agree on both or none
    [Theory]
    [InlineData("none")]
    [InlineData("all")]
    [InlineData("after the first")]
    public async Task ChatLinks_TwoStacks_BothUsedUp_OrBothStay(string refusal)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 9, 1);
        await world.Shop.BuyAsync(player, 9, 1);
        await world.Queue.FlushAsync();
        var stacks = player.Inventory.Items.Where(x => x.ItemId == PRISM).ToList();
        stacks.Should().HaveCount(2).And.OnlyContain(x => x.Count == 1);
        foreach (var stack in stacks) stack.Sockets[0] = (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600;
        if (refusal == "all") await world.FailItemsAsync(true);
        if (refusal == "after the first") world.FailItemsAfterTheFirst();

        var paid = false;
        try
        {
            paid = await ChatTags.PayAsync(player, TwoLinks);
        }
        catch (DeadLetterException)
        {
            stacks.Should().OnlyContain(x => x.Count == 1, "a refusal puts every count back");
        }

        await world.FailItemsAsync(false);
        await world.Queue.FlushAsync();
        var inMemory = player.Inventory.Items.Count(x => x.ItemId == PRISM);
        var inDatabase = (await world.DatabaseStateAsync()).Split($"{PRISM}x1@").Length - 1;
        (inMemory, inDatabase).Should().Be(paid ? (0, 0) : (2, 2), "both stacks or none, as the message");
        if (refusal == "none") paid.Should().BeTrue();
        if (refusal == "all") paid.Should().BeFalse();
        player.Dispose();
    }

    // Expired prisms do not pay for a link (IsHeld): refused, nothing used up
    [Fact]
    public async Task ChatLink_ExpiredPrisms_DoNotCount()
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 8, 1);
        await world.Queue.FlushAsync();
        var prisms = player.Inventory.Items.Single(x => x.ItemId == PRISM);
        prisms.Sockets[0] = 1; // ended long ago

        (await ChatTags.PayAsync(player, TwoLinks)).Should().BeFalse();

        prisms.Count.Should().Be(3);
        player.Dispose();
    }

    // The database refuses the book: the book stays (all five), and nothing is read (experience, level, delay)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task SkillBookRefused_TheBookStays_NothingIsRead(DatabaseProvider provider)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 5, 1);
        await world.Queue.FlushAsync();
        var book = player.Inventory.Items.Single(x => x.ItemId == BOOK);
        var skill = player.Skills[ESkill.LEADERSHIP]!;
        var before = (player.GetPoint(EPoint.EXPERIENCE), skill.Level, skill.NextReadTime);
        await world.FailItemsAsync(true);

        await FluentActions.Awaiting(() => world.UseAsync(player, book)).Should().ThrowAsync<DeadLetterException>();

        book.Count.Should().Be(5);
        player.Inventory.Items.Should().Contain(book);
        (player.GetPoint(EPoint.EXPERIENCE), skill.Level, skill.NextReadTime).Should().Be(before);
        await world.FailItemsAsync(false);
        (await world.DatabaseStateAsync()).Should().Contain($"{BOOK}x5@");
        player.Dispose();
    }

    // USE_AFFECT (71001): used, it is gone (written) and the affect is on; refused by the database, the item stays and
    // no affect is added
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AffectItem_UsedUpAndOn_OrRefusedAndNothing(bool refused)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 6, 1);
        await world.Queue.FlushAsync();
        var scroll = player.Inventory.Items.Single(x => x.ItemId == NO_BOOK_DELAY);
        if (refused) await world.FailItemsAsync(true);

        var use = () => world.UseAsync(player, scroll);

        if (refused) await use.Should().ThrowAsync<DeadLetterException>();
        else await use();
        player.Inventory.Items.Contains(scroll).Should().Be(refused);
        player.HasAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY).Should().Be(!refused);
        await world.FailItemsAsync(false);
        await world.Queue.FlushAsync();
        (await world.DatabaseStateAsync()).Contains($"{NO_BOOK_DELAY}x1@").Should().Be(refused);
        player.Dispose();
    }

    // Not used up: a USE_AFFECT the server does not do yet (511), or a book affect already on (once per type)
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AffectItem_NotDoneOrAlreadyOn_IsNotUsedUp(bool alreadyOn)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, alreadyOn ? (byte)6 : (byte)7, 1);
        await world.Queue.FlushAsync();
        var id = alreadyOn ? NO_BOOK_DELAY : NO_DEATH_PENALTY;
        var scroll = player.Inventory.Items.Single(x => x.ItemId == id);
        if (alreadyOn)
        {
            player.AddAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY, EApplyType.NONE, 0, 0, 60, 0, evenIfZero: true);
        }

        await world.UseAsync(player, scroll);

        scroll.Count.Should().Be(1);
        player.Inventory.Items.Should().Contain(scroll);
        player.HasAffect(511).Should().BeFalse();
        await world.Queue.FlushAsync();
        (await world.DatabaseStateAsync()).Should().Contain($"{id}x1@");
        player.Dispose();
    }

    // The database refuses the book read during the wait with both book affects on: the book stays and neither affect
    // is used up (they go only with a committed read)
    [Fact]
    public async Task SkillBookRefused_TheBookAffectsStay()
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 5, 1);
        await world.Queue.FlushAsync();
        var book = player.Inventory.Items.Single(x => x.ItemId == BOOK);
        player.Skills.SetSkillNextReadTime(ESkill.LEADERSHIP, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600);
        player.AddAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY, EApplyType.NONE, 0, 0, 536870911, 0, evenIfZero: true);
        player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 536870911, 0, evenIfZero: true);
        await world.FailItemsAsync(true);

        await FluentActions.Awaiting(() => world.UseAsync(player, book)).Should().ThrowAsync<DeadLetterException>();

        book.Count.Should().Be(5);
        player.HasAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY).Should().BeTrue();
        player.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
        await world.FailItemsAsync(false);
        player.Dispose();
    }

    // A book read and its book used up in one unit: a crash right after the use (no logout save) keeps the read too.
    // The skill row and the experience were saved only at the logout, so the crash kept the book used up and lost the
    // read (and its wait)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task SkillBook_ThenCrash_TheReadIsKeptWithTheBook(DatabaseProvider provider)
    {
        _provider.Should().Be(provider);
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 5, 1);
        await world.Queue.FlushAsync();
        var book = player.Inventory.Items.Single(x => x.ItemId == BOOK);

        await world.UseAsync(player, book);

        var skill = (Skill)player.Skills[ESkill.LEADERSHIP]!;
        var read = (skill.Level, skill.ReadsRequired, skill.NextReadTime, player.GetPoint(EPoint.EXPERIENCE));
        skill.NextReadTime.Should().BePositive("the read sets the wait");
        var next = await CrashAndLoginAsync(player);
        (await _world!.DatabaseStateAsync()).Should().Contain($"{BOOK}x4@");
        var saved = (Skill)next.Skills[ESkill.LEADERSHIP]!;
        (saved.Level, saved.ReadsRequired, saved.NextReadTime, next.GetPoint(EPoint.EXPERIENCE)).Should().Be(read);
        next.Dispose();
    }

    // The stat reset item (70014) and its /stat- in one unit: a crash right after the use keeps both. The count was
    // saved only with the next player save, so the crash kept the item used up and lost the reset
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task StatResetItem_ThenCrash_TheResetIsKeptWithTheItem(DatabaseProvider provider)
    {
        _provider.Should().Be(provider);
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 10, 1);
        await world.Queue.FlushAsync();
        var item = player.Inventory.Items.Single(x => x.ItemId == STAT_RESET);

        await world.UseAsync(player, item);

        player.Inventory.Items.Should().NotContain(item);
        player.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(1u);
        var next = await CrashAndLoginAsync(player);
        (await _world!.DatabaseStateAsync()).Should().NotContain($"{STAT_RESET}x");
        next.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(1u);
        next.Dispose();
    }

    // Refused by the database, the stat reset item stays and no reset is given (the undo of its effect)
    [Fact]
    public async Task StatResetItemRefused_TheItemStays_NoReset()
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 10, 1);
        await world.Queue.FlushAsync();
        var item = player.Inventory.Items.Single(x => x.ItemId == STAT_RESET);
        await world.FailItemsAsync(true);

        await FluentActions.Awaiting(() => world.UseAsync(player, item)).Should().ThrowAsync<DeadLetterException>();

        player.Inventory.Items.Should().Contain(item);
        player.GetPoint(EPoint.STAT_RESET_COUNT).Should().Be(0u);
        await world.FailItemsAsync(false);
        (await world.DatabaseStateAsync()).Should().Contain($"{STAT_RESET}x1@");
        player.Dispose();
    }

    // Review of #181: the player has its skill's row twice (no unique index on player and skill; the logout save
    // takes the first). The book's skill row in the unit took them as a dictionary, threw, and every read was a
    // dead letter
    [Fact]
    public async Task SkillBook_TheSkillRowTwice_TheReadIsWritten()
    {
        var world = _world!;
        await world.ResetAsync();
        await using (var scope = world.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            for (var i = 0; i < 2; i++)
            {
                db.PlayerSkills.Add(new QuantumCore.Game.Persistence.Entities.PlayerSkill
                {
                    Id = Guid.NewGuid(), PlayerId = PID, SkillId = (uint)ESkill.LEADERSHIP, ReadsRequired = 0,
                    MasterType = ESkillMasterType.NORMAL, Level = 0, NextReadTime = 0, CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow,
                });
            }

            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 5, 1);
        await world.Queue.FlushAsync();
        var deadLettered = world.Queue.DeadLettered;

        await world.UseAsync(player, player.Inventory.Items.Single(x => x.ItemId == BOOK));

        world.Queue.DeadLettered.Should().Be(deadLettered);
        (await world.DatabaseStateAsync()).Should().Contain($"{BOOK}x4@");
        player.Dispose();
    }

    // Review of #181: the logout save while the book's unit is being refused. The skills were written directly
    // (not filtered by the dead letter) and saved the refused read from memory; now they are queued behind that
    // unit, which is dead-lettered, so the logout save is discarded with it
    [Fact]
    public async Task SkillBookRefused_DuringTheLogoutSave_TheReadIsNotSaved()
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, 5, 1);
        await world.Queue.FlushAsync();
        await world.FailItemsAsync(true);

        var use = world.UseAsync(player, player.Inventory.Items.Single(x => x.ItemId == BOOK)); // in its commit
        await player.OnDespawnAsync();
        await FluentActions.Awaiting(() => use).Should().ThrowAsync<DeadLetterException>();

        await world.FailItemsAsync(false);
        await world.Queue.FlushAsync();
        await using var scope = world.Services.CreateAsyncScope();
        (await scope.ServiceProvider.GetRequiredService<GameDbContext>().PlayerSkills
            .AnyAsync(x => x.PlayerId == PID && x.NextReadTime > 0, TestContext.Current.CancellationToken))
            .Should().BeFalse("the read was refused");
        player.Dispose();
    }

    /// <summary>The process dies with the player in game (no logout save), and it logs in again from the database</summary>
    private async Task<PlayerEntity> CrashAndLoginAsync(PlayerEntity player)
    {
        player.Dispose();
        try
        {
            await _world!.KillAsync();
        }
        finally
        {
            _world = CreateWorld();
        }

        return await _world.LoginAsync();
    }

    /// <summary>The player leaves as the game does it: saved (OnDespawnAsync), then out of the map (OnDespawn)</summary>
    private static async Task LogoutAsync(PlayerEntity player)
    {
        await player.OnDespawnAsync();
#pragma warning disable VSTHRD103, CA1849 // not the same call: the map's despawn (stops the affect timers) after the save
        player.OnDespawn();
#pragma warning restore VSTHRD103, CA1849
        player.Dispose();
    }

    private async Task<Dictionary<uint, int>> SavedAffectsAsync()
    {
        await _world!.Queue.FlushAsync();
        await using var scope = _world.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<GameDbContext>().PlayerAffects
            .Where(x => x.PlayerId == PID).ToDictionaryAsync(x => x.Type, x => x.Duration);
    }

    private const uint BUFF = 94; // a timed buff (a skill's affect: its type is the skill), 60 s on attack speed

    // The affects survive a relog (the original's affect table): the book affect (512, 536870911 s) and a timed buff
    // with the time it had left at the logout. The time counts while online only, as the original's (ProcessAffect
    // counts it down each second, SaveAffect writes what is left): an hour offline takes nothing off.
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Affects_Relog_KeptWithTheirTimeLeft_OfflineTimeNotCounted(DatabaseProvider provider)
    {
        _provider.Should().Be(provider);
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 536870911, 0, evenIfZero: true);
        player.AddAffect(BUFF, EApplyType.ATTACK_SPEED, 10, 0, 60, 0);
        for (var i = 0; i < 20; i++) world.Tick(); // 20 s online

        await LogoutAsync(player);
        (await SavedAffectsAsync()).Should().BeEquivalentTo(new Dictionary<uint, int>
        {
            [PlayerSkills.AFFECT_SKILL_BOOK_BONUS] = 536870911 - 20, [BUFF] = 40,
        });
        world.Tick(3600); // offline

        var next = await world.LoginAsync();
        next.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
        next.GetAffectBonus(EApplyType.ATTACK_SPEED).Should().Be(10);
        next.AffectsToSave().Should().Contain(new AffectData(BUFF, (byte)EApplyType.ATTACK_SPEED, 10, 0, 40, 0));
        for (var i = 0; i < 39; i++) world.Tick();
        next.HasAffect(BUFF).Should().BeTrue("40 s were left");
        world.Tick(2);
        next.HasAffect(BUFF).Should().BeFalse();
        next.GetAffectBonus(EApplyType.ATTACK_SPEED).Should().Be(0);
        (await SavedAffectsAsync()).Keys.Should().Equal(PlayerSkills.AFFECT_SKILL_BOOK_BONUS);
        next.Dispose();
    }

    // An affect whose time ran out while playing is deleted when it ends: the next login does not bring it back (also
    // after a crash, which does not get to the logout save)
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Affect_ExpiredWhilePlaying_NotBackAfterTheRelog(bool crash)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        player.AddAffect(BUFF, EApplyType.ATTACK_SPEED, 10, 0, 5, 0);
        (await SavedAffectsAsync()).Should().ContainKey(BUFF);
        for (var i = 0; i < 6; i++) world.Tick();
        player.HasAffect(BUFF).Should().BeFalse();
        await world.Queue.FlushAsync();

        if (crash)
        {
            player.Dispose();
            await world.KillAsync();
            _world = world = CreateWorld();
        }
        else
        {
            await LogoutAsync(player);
        }

        var next = await world.LoginAsync();
        next.HasAffect(BUFF).Should().BeFalse();
        (await SavedAffectsAsync()).Should().BeEmpty();
        next.Dispose();
    }

    // Before EnterGame put the saved affects back, nothing saves the affects: a session that ends while it loads (or
    // a passive skill set at the load) does not delete them
    [Fact]
    public async Task Affects_LeftWhileLoading_StaySaved()
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 536870911, 0, evenIfZero: true);
        await LogoutAsync(player);

        var data = await world.Services.GetRequiredService<IDbPlayerRepository>().GetPlayerAsync(PID);
        var loading = ActivatorUtilities.CreateInstance<PlayerEntity>(world.Services, data!,
            Substitute.For<IGameConnection>());
        await loading.LoadAsync(); // no EnterGame
        await LogoutAsync(loading);

        (await SavedAffectsAsync()).Keys.Should().Equal(PlayerSkills.AFFECT_SKILL_BOOK_BONUS);
    }

    // The database refuses the affects (dead letter): the player is disconnected and the next login has the affects
    // the database had, not the refused one
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task AffectRefused_DeadLetter_NextLoginHasTheSavedOnes(DatabaseProvider provider)
    {
        _provider.Should().Be(provider);
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        player.AddAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS, EApplyType.NONE, 0, 0, 536870911, 0, evenIfZero: true);
        await world.Queue.FlushAsync();
        var deadLettered = world.Queue.DeadLettered;
        await world.FailItemsAsync(true);

        player.AddAffect(BUFF, EApplyType.ATTACK_SPEED, 10, 0, 60, 0);
        await world.Queue.FlushAsync();
        await world.FailItemsAsync(false);

        world.Queue.DeadLettered.Should().Be(deadLettered + 1);
        player.Connection.Received().Close();
        await LogoutAsync(player); // saves nothing after the dead letter
        (await SavedAffectsAsync()).Keys.Should().Equal(PlayerSkills.AFFECT_SKILL_BOOK_BONUS);
        var next = await world.LoginAsync();
        next.HasAffect(PlayerSkills.AFFECT_SKILL_BOOK_BONUS).Should().BeTrue();
        next.HasAffect(BUFF).Should().BeFalse();
        next.Dispose();
    }

    // The book read during the wait uses up the scroll's affect (513) in the unit that uses up the book: a crash
    // right after keeps both or neither (the property tests above crash at every point; this one shrunk by hand)
    [Fact]
    public Task ScrollThenReadDuringTheWait_ThenCrash_BookAndAffectTogether() =>
        RunAsync([new Buy(5), new Read(0), new Buy(6), new Scroll(0), new Flush(), new Read(0), new Crash()]);

    // Review of #156: the scroll's affect goes in the unit that uses the scroll up. With them in two units, a crash
    // right after the use left the scroll gone and no affect in the database
    [Fact]
    public Task ScrollThenCrash_ScrollAndAffectTogether() => RunAsync([new Buy(6), new Scroll(0), new Crash()]);

    /// <summary>
    /// Review of #156, without timing: the database refuses only the affects. The unit with the item is refused with
    /// them, so the scroll (or the book read during the wait with 513) stays in memory and in the database, and the
    /// affects stay as they were. In two units the item's change was committed on its own.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AffectsRefused_TheItemUseIsRefusedWithThem(bool read)
    {
        var world = _world!;
        await world.ResetAsync();
        var player = await world.LoginAsync();
        await world.Shop.BuyAsync(player, read ? (byte)5 : (byte)6, 1);
        var item = player.Inventory.Items.Single();
        var count = item.Count;
        if (read)
        {
            player.Skills.SetSkillNextReadTime(ESkill.LEADERSHIP, (int)DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 3600);
            player.AddAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY, EApplyType.NONE, 0, 0, 536870911, 0,
                evenIfZero: true);
        }

        player.AddAffect(BUFF, EApplyType.ATTACK_SPEED, 10, 0, 600, 0); // the read's affects are not all gone then
        await world.Queue.FlushAsync();
        var saved = (await SavedAffectsAsync()).Keys.ToArray();
        _writeFailures.When(command => WriteFailures.Matches("INSERT", "PlayerAffects")(command) ||
                                       WriteFailures.Matches("DELETE", "PlayerAffects")(command));
        try
        {
            await FluentActions.Awaiting(() => world.UseAsync(player, item)).Should().ThrowAsync<DeadLetterException>();
        }
        finally
        {
            _writeFailures.Stop();
        }

        item.Count.Should().Be(count);
        player.Inventory.Items.Should().Contain(item);
        player.HasAffect(PlayerSkills.AFFECT_SKILL_NO_BOOK_DELAY).Should().Be(read, "neither added nor used up");
        (await world.DatabaseStateAsync()).Should().Contain($"{item.ItemId}x{count}@");
        (await SavedAffectsAsync()).Keys.Should().BeEquivalentTo(saved);
        player.Dispose();
    }

    private async Task RunAsync(Op[] ops) => await RunAsync(ops, memoryIsTheDatabase: false);

    /// <param name="memoryIsTheDatabase">also check, when a failure ends, that memory before the relogin is what
    /// the database has (the refused operations were undone); true only when nothing was queued before the failure
    /// that the dead letter could discard</param>
    private async Task RunAsync(Op[] ops, bool memoryIsTheDatabase)
    {
        var world = _world!;
        await world.ResetAsync();
        var session = await world.LoginAsync();
        var history = new List<State> { State.Of(session, world.Map) }; // since the database was last == memory
        var failing = 0; // operations left with the database failing
        var deadLettered = 0L; // dead letters before the failure started

        foreach (var op in ops)
        {
            world.Tick(); // 1 s: the drop limit; the ground timers (minutes) never run out in 50 operations
            switch (op)
            {
                case Crash:
                    session.Dispose();
                    try
                    {
                        await world.KillAsync();
                    }
                    finally
                    {
                        // a kill that throws still leaves a world for the next samples: on the dead one every
                        // sample failed with "already stopped" and the shrink hid the real failure
                        _world = world = CreateWorld();
                    }

                    if (failing > 0) await world.FailItemsAsync(false);
                    failing = 0;
                    session = await world.LoginAsync(); // the ground was in memory: gone
                    await world.ShouldBeOneOfAsync(history, ground: false);
                    history = [State.Of(session, world.Map)];
                    continue;
                case DatabaseFails fails:
                    if (failing == 0)
                    {
                        deadLettered = world.Queue.DeadLettered;
                        await world.FailItemsAsync(true);
                    }

                    failing = Math.Max(failing, fails.Operations);
                    continue;
                case Flush:
                    await world.Queue.FlushAsync();
                    break;
                case Shutdown shutdown when failing == 0:
                    string saved;
                    try
                    {
                        saved = await ShutdownAsync(world, session, shutdown.Then);
                    }
                    finally
                    {
                        _world = world = CreateWorld(); // like the crash: a failed check leaves no stopped world behind
                    }

                    (await world.DatabaseStateAsync()).Should().Be(saved, "nothing is written after the shutdown");
                    session = await world.LoginAsync();
                    history = [State.Of(session, world.Map)];
                    continue;
                case Shutdown:
                    continue; // during a failure the drain waits for the dead letter: the crash covers it
            }

            var before = State.Of(session, world.Map);
            var refused = false;
            try
            {
                session = await ApplyAsync(world, session, op, failing > 0);
            }
            catch (DeadLetterException) when (failing > 0)
            {
                // the change was refused (dead letter): the handler failed, the session is disconnected
                refused = true;
            }

            world.Tick(0); // the map adds and removes entities in its update
            var after = State.Of(session, world.Map);
            history.Add(after);
            if (refused)
            {
                // memory, before any relogin: a refused operation undid itself (bonuses, sockets, gold, slots, ground)
                (after.Saved, after.Ground).Should().Be((before.Saved, before.Ground),
                    "{0} was refused, so memory is as it was before it", op);
            }

            if (failing > 0)
            {
                if (--failing == 0)
                {
                    (session, history) = await EndFailureAsync(world, session, history, deadLettered, memoryIsTheDatabase);
                }

                continue;
            }

            after.ShouldFollow(before, op);
            if (op is Flush or Warp)
            {
                (await world.DatabaseStateAsync()).Should().Be(after.Saved, "after {0} the database is the memory", op);
                history = [after];
            }
        }

        if (failing > 0)
        {
            (session, _) = await EndFailureAsync(world, session, history, deadLettered, memoryIsTheDatabase);
        }

        await world.Queue.FlushAsync();
        (await world.DatabaseStateAsync()).Should().Be(State.Of(session, world.Map).Saved, "at the end");
        session.Dispose();
    }

    /// <summary>
    /// S1-102: the host stops (the queue drains: the database is the memory), then <paramref name="then"/> comes in
    /// before the session ends. Nothing of it is written; if it was refused (stopped), memory is as before it, like a
    /// dead letter; either way it moves value only as the shop prices it. The process ends; returns what memory was at
    /// the stop, which the next world finds in the database.
    /// </summary>
    private static async Task<string> ShutdownAsync(World world, PlayerEntity session, Op then)
    {
        try
        {
            await world.Queue.StopAsync(CancellationToken.None);
            var stop = State.Of(session, world.Map);
            (await world.DatabaseStateAsync()).Should().Be(stop.Saved, "the shutdown writes everything queued");
            var refused = false;
            try
            {
                session = await ApplyAsync(world, session, then, failing: true); // a warp loads what the database has
            }
            catch (WriteBehindStoppedException)
            {
                refused = true;
            }

            world.Tick(0);
            var after = State.Of(session, world.Map);
            if (refused)
            {
                (after.Saved, after.Ground).Should().Be((stop.Saved, stop.Ground),
                    "{0} after the shutdown was refused, so memory is as it was before it", then);
            }

            after.ShouldFollow(stop, then);
            return stop.Saved;
        }
        finally
        {
            session.Dispose();
            await world.KillAsync(); // also after a failed check: the dead world's services are not left behind
        }
    }

    /// <summary>
    /// The database works again. Without a dead letter everything is written (database == memory); with one, the
    /// session was disconnected: the database and the ground are as they were after some earlier operation, and
    /// the player logs in again from the database.
    /// </summary>
    private static async Task<(PlayerEntity, List<State>)> EndFailureAsync(World world, PlayerEntity session,
        List<State> history, long deadLetteredBefore, bool memoryIsTheDatabase)
    {
        // the failure lasts until the queue has decided (dead letter or written): else a retry that happens to
        // come after the recovery decides it, and the same sequence passes or fails with the timing
        await world.Queue.FlushAsync();
        await world.FailItemsAsync(false);
        await world.Queue.FlushAsync();
        if (world.Queue.DeadLettered == deadLetteredBefore)
        {
            (await world.DatabaseStateAsync()).Should().Be(State.Of(session, world.Map).Saved,
                "without a dead letter everything queued during the failure is written once it ends");
            return (session, [State.Of(session, world.Map)]);
        }

        await world.ShouldBeOneOfAsync(history, ground: true);
        if (memoryIsTheDatabase)
        {
            (await world.DatabaseStateAsync()).Should().Be(State.Of(session, world.Map).Saved,
                "the refused operations were undone in memory");
        }

        session.Dispose(); // disconnected; its saves are ignored after the dead letter
        var next = await world.LoginAsync();
        return (next, [State.Of(next, world.Map)]);
    }

    /// <summary>Applies one operation as the game does it; returns the session (a warp makes a new one)</summary>
    private static async Task<PlayerEntity> ApplyAsync(World world, PlayerEntity session, Op op, bool failing)
    {
        var items = session.Inventory.Items.OrderBy(x => x.Position).ToArray();
        ItemInstance? Item(int index) => items.Length == 0 ? null : items[index % items.Length];
        switch (op)
        {
            case Buy buy:
                await world.Shop.BuyAsync(session, buy.Position, 1);
                break;
            case Sell sell when Item(sell.Index) is { } item:
                await world.Shop.SellAsync(session, (byte)item.Position, sell.Count);
                break;
            case Drop drop when Item(drop.Index) is { } item:
                await session.DropItemAsync(item, drop.Count);
                break;
            case DropGold gold:
                await session.DropGoldAsync(gold.Amount);
                break;
            case Pickup pickup:
                var ground = World.Ground(world.Map);
                if (ground.Length > 0) await session.PickupAsync(ground[pickup.Index % ground.Length]);
                break;
            case Move move when Item(move.Index) is { } item:
                await new ItemMoveHandler(NullLogger<ItemMoveHandler>.Instance).ExecuteAsync(
                    new GamePacketContext<ItemMove>(new ItemMove
                    {
                        FromWindow = WindowType.INVENTORY, FromPosition = (ushort)item.Position,
                        ToWindow = WindowType.INVENTORY, ToPosition = move.To,
                    }, session.Connection));
                break;
            case Equip equip when Worn(session).Concat(items).Where(x => x.ItemId == SINGLE).ToArray() is { Length: > 0 } singles:
                await world.UseAsync(session, singles[equip.Index % singles.Length]);
                break;
            case Socket socket when items.Where(x => x.ItemId == STONE).ToArray() is { Length: > 0 } stones &&
                                    Worn(session).Concat(items).Where(x => x.ItemId == SINGLE).ToArray() is
                                        { Length: > 0 } targets:
                await world.UseOnAsync(session, stones[socket.Stone % stones.Length],
                    targets[socket.Target % targets.Length]);
                break;
            case Bonus bonus when items.Where(x => x.ItemId is ADD_BONUS or CHANGE_BONUS).ToArray() is
                                      { Length: > 0 } bonusItems &&
                                  Worn(session).Concat(items).Where(x => x.ItemId == SINGLE).ToArray() is
                                      { Length: > 0 } targets:
                await world.UseOnAsync(session, bonusItems[bonus.Item % bonusItems.Length],
                    targets[bonus.Target % targets.Length]);
                break;
            case Take take when Item(take.Index) is { } item:
                await session.TakeItemAsync(item, take.Count);
                break;
            case Destroy destroy when Worn(session).Concat(items).ToArray() is { Length: > 0 } all:
                var (window, position) = session.ToClientItemPosition(all[destroy.Index % all.Length].Window,
                    all[destroy.Index % all.Length].Position);
                await new ItemDestroyHandler().ExecuteAsync(new GamePacketContext<ItemDestroy>(
                    new ItemDestroy { Window = window, Position = position }, session.Connection));
                break;
            case Read read when items.Where(x => x.ItemId == BOOK).ToArray() is { Length: > 0 } books:
                await world.UseAsync(session, books[read.Index % books.Length]);
                break;
            case Scroll scroll when items.Where(x => x.ItemId == NO_BOOK_DELAY).ToArray() is { Length: > 0 } scrolls:
                await world.UseAsync(session, scrolls[scroll.Index % scrolls.Length]);
                break;
            case Enchant enchant when Item(enchant.Index) is { ItemId: SINGLE } item:
                item.Sockets[1] = enchant.Value; // never the open socket 2, where a stone goes
                item.Attributes[6] = new ItemAttribute(7, enchant.Value);
                world.Queue.SaveItem(item);
                break;
            case Warp:
                session.Teleport(0, 0); // flushes, then the destination core loads the player from the database
                await Warps.DoneAsync(session);
                var memory = State.Of(session, world.Map).Saved;
                var saved = await world.DatabaseStateAsync();
                if (!failing) // with a dead letter the destination loads an earlier moment (checked at the end)
                {
                    saved.Should().Be(memory, "the destination core reads the database");
                }

                var next = await world.LoginAsync();
                await session.OnDespawnAsync();
                session.Dispose();
                State.Of(next, world.Map).Saved.Should().Be(saved, "the destination loads what the database has");
                return next;
        }

        return session;
    }

    /// <summary>What the player has (as saved: inventory, gold and affects) and what is on the ground</summary>
    // Usables: stones (in the bag, on the ground or in a socket) and bonus items, used up one by one, never sold
    private sealed record State(string Saved, string Ground, long Gold, long Singles, long Stacks, long Usables)
    {
        public static State Of(PlayerEntity player, Map map)
        {
            var inventory = player.Inventory.Items.Concat(Worn(player)).ToArray();
            var ground = World.Ground(map);
            var gold = (long)player.GetPoint(EPoint.GOLD);
            return new State(
                SavedKey(inventory, gold, player.AffectsToSave().Select(x => x.Type)),
                GroundKey(ground),
                gold + ground.Where(x => x.Item.ItemId == GOLD_VNUM).Sum(x => (long)x.Amount),
                Count(SINGLE), Count(STACK), Count(STONE) + Count(ADD_BONUS) + Count(CHANGE_BONUS) + Count(BOOK));

            long Count(uint vnum) => inventory.Concat(ground.Select(x => x.Item))
                .Where(x => x.ItemId == vnum).Sum(x => (long)x.Count) +
                // a stone put in a socket is still there, held or broken: never lost, never also in the bag
                (vnum == STONE ? inventory.Concat(ground.Select(x => x.Item)).Sum(x => (long)x.Sockets.Count(s =>
                    s is (int)STONE or (int)MetinStones.BROKEN_STONE)) : 0);
        }

        public static string GroundKey(IEnumerable<GroundItem> ground) => string.Join(",",
            ground.Select(x => x.Item.ItemId == GOLD_VNUM ? $"g{x.Amount}" : $"{x.Item.ItemId}x{x.Item.Count}{Slots(x.Item)}").Order());

        /// <summary>
        /// Gold, items, each with its <see cref="ItemInstance.Id"/> (a row is one instance), and the affect types (their
        /// time goes by with the ticks, so it is not compared)
        /// </summary>
        public static string SavedKey(IEnumerable<ItemInstance> items, long gold, IEnumerable<uint> affects) =>
            $"gold {gold}: " + string.Join(",", items.Select(x => $"{x.ItemId}x{x.Count}@{x.Position}#{x.Id:N}{Slots(x)}").Order()) +
            " affects " + string.Join(",", affects.Order());

        // Sockets and bonuses (F2-01): an item that lost or mixed them up is not the same item
        private static string Slots(ItemInstance item) =>
            $"[{string.Join("/", item.Sockets)}|{string.Join("/", item.Attributes.Select(a => $"{a.Type}:{a.Value}"))}]";

        /// <summary>Only the shop changes the universe, by exactly the price and the item</summary>
        public void ShouldFollow(State before, Op op)
        {
            var delta = (Gold - before.Gold, Singles - before.Singles, Stacks - before.Stacks, Usables - before.Usables);
            var allowed = op switch
            {
                Buy { Position: 0 } => new[] { (0L, 0L, 0L, 0L), (-10L, 1L, 0L, 0L) },
                Buy { Position: 1 } => [(0L, 0L, 0L, 0L), (-50L, 0L, 5L, 0L)],
                Buy { Position: 5 } => [(0L, 0L, 0L, 0L), (-50L, 0L, 0L, 5L)], // 5 books
                Buy { Position: 6 } => [(0L, 0L, 0L, 0L), (-10L, 0L, 0L, 0L)], // a scroll: not counted, used up for its affect
                Buy => [(0L, 0L, 0L, 0L), (-20L, 0L, 0L, 1L)], // a stone or a bonus item
                Bonus or Read => [(0L, 0L, 0L, 0L), (0L, 0L, 0L, -1L)], // refused, or one used (worked or not)
                // like the original: price x count / 5, less 3% (a single at 10: 2; a stack of c at 50: 10c - 3%)
                // the quest gives nothing back here: it only takes (a whole single with its stones, a stone, or 1-5 of a
                // stack); a destroyed item goes whole
                Take or Destroy => [(0L, 0L, 0L, 0L), (0L, -1L, 0L, 0L), (0L, -1L, 0L, -1L), (0L, -1L, 0L, -2L), (0L, -1L, 0L, -3L),
                    (0L, 0L, 0L, -1L), (0L, 0L, -1L, 0L), (0L, 0L, -2L, 0L), (0L, 0L, -3L, 0L), (0L, 0L, -4L, 0L),
                    (0L, 0L, -5L, 0L), (0L, 0L, 0L, -2L), (0L, 0L, 0L, -3L), (0L, 0L, 0L, -4L), (0L, 0L, 0L, -5L)],
                // a single sold goes with the stones in its sockets (up to 3)
                Sell => [(0L, 0L, 0L, 0L), (2L, -1L, 0L, 0L), (2L, -1L, 0L, -1L), (2L, -1L, 0L, -2L), (2L, -1L, 0L, -3L),
                    (10L, 0L, -1L, 0L), (20L, 0L, -2L, 0L), (30L, 0L, -3L, 0L), (39L, 0L, -4L, 0L), (49L, 0L, -5L, 0L)],
                _ => [(0L, 0L, 0L, 0L)],
            };
            allowed.Should().Contain(delta, "{0} moves value only as the shop prices it ({1} -> {2})", op, before, this);
        }
    }

    /// <summary>One server process: services (the queue), map, shop; rebuilt after a crash on the same database</summary>
    private sealed class World : IAsyncDisposable
    {
        private readonly FakeTimeProvider _time = new();
        private WriteFailures _writeFailures = null!;
        private readonly IWorld _gameWorld = Substitute.For<IWorld>();

        private readonly EventSystem _events;
        private readonly ServerClock _clock;
        private uint _vid;
        private int _rolls;

        private World(ServiceProvider services)
        {
            Services = services;
            Queue = services.GetRequiredService<WriteBehindQueue>();
            Queue.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
            _events = services.GetRequiredService<EventSystem>();
            _clock = new ServerClock(_time);
            _gameWorld.GenerateVid().Returns(_ => ++_vid);
            Warps.SaveOnDespawn(_gameWorld);
            _gameWorld.GetMapHost(Arg.Any<int>(), Arg.Any<int>()).Returns(new CoreHost(IPAddress.Loopback, 13001));
            Map = new Map(Substitute.For<IMonsterManager>(), Substitute.For<IAnimationManager>(),
                Substitute.For<ICacheManager>(), _gameWorld, NullLogger.Instance, Substitute.For<ISpawnPointProvider>(),
                Substitute.For<IMapAttributeProvider>(), Substitute.For<IDropProvider>(), Substitute.For<IServerBase>(),
                "test", new Coordinates(), 1, 1, null, services);
            var itemManager = services.GetRequiredService<IItemManager>();
            Shop = new Shop(itemManager, NullLogger.Instance);
            Shop.AddItem(SINGLE, 1, 10); // position 0
            Shop.AddItem(STACK, 5, 50); // position 1
            Shop.AddItem(STONE, 1, 20); // position 2
            Shop.AddItem(CHANGE_BONUS, 1, 20); // position 3
            Shop.AddItem(ADD_BONUS, 1, 20); // position 4
            Shop.AddItem(BOOK, 5, 50); // position 5
            Shop.AddItem(NO_BOOK_DELAY, 1, 10); // position 6
            Shop.AddItem(NO_DEATH_PENALTY, 1, 10); // position 7: not in the generated operations
            Shop.AddItem(PRISM, 3, 10); // position 8: not in the generated operations
            Shop.AddItem(PRISM, 1, 10); // position 9: one prism, a stack of its own
            Shop.AddItem(STAT_RESET, 1, 10); // position 10: not in the generated operations
            Shop.AddItem(SOUL_STONE, 2, 10); // position 11: not in the generated operations either
        }

        public ServiceProvider Services { get; }
        public WriteBehindQueue Queue { get; }
        public Map Map { get; }
        public Shop Shop { get; }

        public static World Create(DatabaseProvider provider, string connectionString, IItemManager itemManager,
            WriteFailures writeFailures)
        {
            World? world = null;
            var services = new ServiceCollection()
                .AddCoreServices(new ConfigurationBuilder().Build())
                .AddGameServices()
                .AddSingleton(Substitute.For<IServerBase>())
                .AddLogging(x => x.ClearProviders()) // thousands of samples: the console would be most of the time
                .AddSingleton(Substitute.For<IHostEnvironment>())
                .AddSingleton<IConfiguration>(_ => new ConfigurationBuilder()
                    .AddQuantumCoreDefaults()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        { "Database:Provider", provider.ToString() }, { "Database:ConnectionString", connectionString },
                    })
                    .Build())
                .AddKeyedSingleton<IRedisStore>(CacheStoreType.SHARED, new InMemoryRedisStore())
                .AddKeyedSingleton<IRedisStore>(CacheStoreType.SERVER, new InMemoryRedisStore())
                .Replace(new ServiceDescriptor(typeof(IItemManager), _ => itemManager, ServiceLifetime.Singleton))
                .Replace(new ServiceDescriptor(typeof(ISkillManager), _ => Leadership(), ServiceLifetime.Singleton))
                .Replace(new ServiceDescriptor(typeof(IExperienceManager), _ => Experience(), ServiceLifetime.Singleton))
                .Replace(new ServiceDescriptor(typeof(IFileProvider), _ => Substitute.For<IFileProvider>(),
                    ServiceLifetime.Singleton))
                .AddSingleton<EventSystem>()
                .Replace(new ServiceDescriptor(typeof(IWorld), _ => world!._gameWorld, ServiceLifetime.Singleton))
                .Replace(new ServiceDescriptor(typeof(TimeProvider), _ => world!._time, ServiceLifetime.Singleton))
                .AddSingleton<IInterceptor>(writeFailures)
                .BuildServiceProvider();
            world = new World(services) { _writeFailures = writeFailures };
            // the bonuses of the singles (1 and 53) are not in it: a change draws all new ones
            services.GetRequiredService<ItemAttributeTables>().Normal = ItemAttributeTables.Parse(string.Join('\n',
                "CRITICAL_PCT 10 1 2 3 5 10 5 0 0 0 0 0 0 0", "PENETRATE_PCT 10 1 2 3 5 10 5 0 0 0 0 0 0 0",
                "ATTACK_BONUS_ORC 20 2 4 6 8 10 5 0 0 0 0 0 0 0"));
            return world;
        }

        // a level up far away: experience changes (a book read costs some), and no level up comes of it
        private static IExperienceManager Experience()
        {
            var experience = Substitute.For<IExperienceManager>();
            experience.GetNeededExperience(Arg.Any<byte>()).Returns(uint.MaxValue);
            return experience;
        }

        // the books' skill: a passive one, so any job in a skill group can read it; and a warrior skill of group A
        // (the seeded player's) for the soul stone, which trains active skills only
        private static ISkillManager Leadership()
        {
            var skills = Substitute.For<ISkillManager>();
            skills.GetSkill(ESkill.LEADERSHIP).Returns(new SkillData
            {
                Id = ESkill.LEADERSHIP, Type = ESkillCategoryType.PASSIVE_SKILLS, MaxLevel = 40,
            });
            skills.GetSkill(ESkill.THREE_WAY_CUT).Returns(new SkillData
            {
                Id = ESkill.THREE_WAY_CUT, Type = ESkillCategoryType.WARRIOR_SKILLS, MaxLevel = 40,
            });
            return skills;
        }

        public static GroundItem[] Ground(Map map) => [.. map.Entities.OfType<GroundItem>()];

        /// <summary>Game time: timed events, then the map (adds and removes entities)</summary>
        public void Tick(double seconds = 1)
        {
            var delta = TimeSpan.FromSeconds(seconds);
            _time.Advance(delta);
            var ctx = new TickContext(_clock, delta, _clock.Now);
            _events.Update(ctx);
            Map.Update(ctx);
        }

        /// <summary>A new sample: no items, the start gold, nothing on the ground</summary>
        public async Task ResetAsync()
        {
            await FailItemsAsync(false); // a failed sample (while shrinking) can stop in the middle of a failure
            await Queue.FlushAsync();
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            await db.Items.ExecuteDeleteAsync();
            await db.PlayerAffects.ExecuteDeleteAsync();
            await db.PlayerSkills.ExecuteDeleteAsync(); // a read writes the skill row: the next sample can read again
            await db.Players.Where(x => x.Id == PID).ExecuteUpdateAsync(x => x
                .SetProperty(p => p.GrandMasterNextReadTime, 0)
                .SetProperty(p => p.Gold, START_GOLD)
                .SetProperty(p => p.StatResetCount, 0u)
                .SetProperty(p => p.Experience, 10_000_000u) // a book read costs 20 000
                .SetProperty(p => p.SkillGroup, (byte)ESkillGroup.BRANCH_A)); // else no book can be read
            foreach (var ground in Ground(Map)) Map.DespawnEntity(ground);
            Tick();
        }

        /// <summary>Uses an item as the client does (ItemUse): equips it, swaps it or takes it off</summary>
        public Task UseAsync(PlayerEntity player, ItemInstance item)
        {
            var (window, position) = player.ToClientItemPosition(item.Window, item.Position);
            return new ItemUseHandler(Services.GetRequiredService<IItemManager>(), NullLogger<ItemUseHandler>.Instance,
                    Services.GetRequiredService<IOptions<GameOptions>>())
                .ExecuteAsync(new GamePacketContext<ItemUse>(new ItemUse { Window = window, Position = position },
                    player.Connection));
        }

        /// <summary>Uses a stone on an item as the client does (ItemUseToItem)</summary>
        public Task UseOnAsync(PlayerEntity player, ItemInstance stone, ItemInstance target)
        {
            var (sourceWindow, sourcePosition) = player.ToClientItemPosition(stone.Window, stone.Position);
            var (targetWindow, targetPosition) = player.ToClientItemPosition(target.Window, target.Position);
            return new ItemUseToItemHandler(Services.GetRequiredService<IItemManager>(),
                    Services.GetRequiredService<ItemAttributeTables>()).ExecuteAsync(
                new GamePacketContext<ItemUseToItem>(new ItemUseToItem
                {
                    SourceWindow = sourceWindow, SourcePosition = sourcePosition, TargetWindow = targetWindow,
                    TargetPosition = targetPosition,
                }, player.Connection));
        }

        /// <summary>Character select and load, as a client (re)connecting: from the database</summary>
        public async Task<PlayerEntity> LoginAsync()
        {
            // like character select (PlayerManager.GetPlayerAsync(account, slot)): the database, never the cache
            var data = await Services.GetRequiredService<IDbPlayerRepository>().GetPlayerAsync(PID)
                ?? throw new InvalidOperationException("seeded player missing");
            var connection = Substitute.For<IGameConnection>();
            connection.Server.Clock.Returns(_clock); // the warp counts the play time
            var player = ActivatorUtilities.CreateInstance<PlayerEntity>(Services, data, connection);
            connection.Player.Returns(player);
            player.RollInclusive = (min, max) => min + ++_rolls * 37 % (max - min + 1); // stones hold or break, replayable
            await player.LoadAsync();
            player.RestoreAffects(); // as EnterGame
            player.PositionX = 0;
            player.PositionY = 0;

            // the shop checks its NPC is on the player's map and near
            var npc = Substitute.For<IEntity>();
            player.Map = Substitute.For<IMap>();
            player.Map.GetEntity(77).Returns(npc);
            Shop.Open(player, 77);
            player.Map = Map;
            npc.Map.Returns(Map);
            return player;
        }

        public async Task<string> DatabaseStateAsync()
        {
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            var items = await db.Items.AsNoTracking()
                .Where(x => x.PlayerId == PID && x.Window == (byte)WindowType.INVENTORY)
                .SelectInstance().ToListAsync();
            var gold = await db.Players.Where(x => x.Id == PID).Select(x => x.Gold).SingleAsync();
            var affects = await db.PlayerAffects.Where(x => x.PlayerId == PID).Select(x => x.Type).ToListAsync();
            return State.SavedKey(items, gold, affects);
        }

        /// <summary>The database is one of these states (and the ground too, if asked), the newest first</summary>
        public async Task ShouldBeOneOfAsync(List<State> history, bool ground)
        {
            var saved = await DatabaseStateAsync();
            var groundNow = State.GroundKey(Ground(Map));
            history.Should().Contain(x => x.Saved == saved && (!ground || x.Ground == groundNow),
                "the database ({0}, ground {1}) is the memory after some operation since the last flush: {2}",
                saved, groundNow, string.Join(" | ", history.Select(x => $"{x.Saved}, ground {x.Ground}")));
        }

        private static readonly Func<System.Data.Common.DbCommand, bool>[] ItemChanges =
            [WriteFailures.Matches("INSERT", "Items"), WriteFailures.Matches("UPDATE", "Items"),
                WriteFailures.Matches("DELETE", "Items"), WriteFailures.Matches("INSERT", "PlayerAffects"),
                WriteFailures.Matches("DELETE", "PlayerAffects")];

        /// <summary>The database refuses every change of the items and affects tables (it still answers SELECT 1)</summary>
        public Task FailItemsAsync(bool fail)
        {
            _writeFailures.When(fail ? command => ItemChanges.Any(x => x(command)) : null);
            return Task.CompletedTask;
        }

        /// <summary>The first item statement goes through, every later one is refused (a refusal half-way); counted
        /// per statement, as one command can batch several (one write unit)</summary>
        public void FailItemsAfterTheFirst()
        {
            var statements = 0;
            _writeFailures.When(command => ItemChanges.Any(x => x(command)) &&
                                           Interlocked.Add(ref statements, System.Text.RegularExpressions.Regex.Count(
                                               command.CommandText, @"\b(INSERT|UPDATE|DELETE)\b",
                                               System.Text.RegularExpressions.RegexOptions.IgnoreCase)) > 1);
        }

        /// <summary>The process dies: the queue stops at once (no drain), the open transaction rolls back</summary>
        public async Task KillAsync()
        {
            try
            {
                Queue.Dispose();
                await Queue.Loop;
            }
            finally
            {
                await DisposeAsync(); // even when the loop throws: the dead world's services are not left behind
            }
        }

        public async ValueTask DisposeAsync() => await Services.DisposeAsync();
    }
}
