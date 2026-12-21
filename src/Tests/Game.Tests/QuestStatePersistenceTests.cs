using AwesomeAssertions;
using Core.Persistence;
using CsCheck;
using Game.Tests.Extensions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSubstitute;
using QuantumCore;
using QuantumCore.API.Core.Models;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;

#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>
/// QM-03: the quest states through the write-behind queue (ADR-003) on a real database; every theory runs on SQLite,
/// MySQL and PostgreSQL (the last two need Docker: they are skipped without it, and run in the CI)
/// </summary>
public class QuestStatePersistenceTests(TestDatabases databases) : IAsyncLifetime
{
    private const uint VNUM = 27001;
    private readonly WriteFailures _writeFailures = new();
    private ServiceProvider _services = null!;
    private WriteBehindQueue _queue = null!;
    private AsyncServiceScope _scope;
    private GameDbContext _db = null!;
    private IQuestStateRepository _repository = null!;
    private uint[] _players = [];

    public async ValueTask InitializeAsync()
    {
        var provider = TestDatabases.CurrentProvider;
        var connectionString = await databases.CreateAsync(provider);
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
        _repository = _scope.ServiceProvider.GetRequiredService<IQuestStateRepository>();
        var players = _scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        for (var i = 0; i < 3; i++)
        {
            await players.CreateAsync(new PlayerData { AccountId = Guid.NewGuid(), Name = $"Player{i}" });
        }

        _players = await _db.Players.Select(x => x.Id).ToArrayAsync(TestContext.Current.CancellationToken);
        _queue.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is null) return; // skipped before the database was built (no Docker)
        _queue.Dispose();
        await _db.DisposeAsync();
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    private static QuestStateData Data(string id, string state, params (string, int)[] flags) =>
        new(id, state, [.. flags.Select(x => new KeyValuePair<string, int>(x.Item1, x.Item2))]);

    private async Task<QuestStateData[]> SavedAsync(uint player)
    {
        await _queue.FlushAsync();
        return [.. (await _repository.GetAsync(player)).OrderBy(x => x.QuestId, StringComparer.Ordinal)
            .Select(x => x with { Flags = [.. x.Flags.OrderBy(f => f.Key, StringComparer.Ordinal)] })];
    }

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Save_StateAndFlags_ComeBackEqualAsync(DatabaseProvider provider)
    {
        _queue.SaveQuestState(_players[0], Data("sino_01", "step5", ("kills", 5), ("neg", -3), ("big", int.MaxValue)));
        _queue.SaveQuestState(_players[0], Data("sino_02", "", ("a", 1)));
        _queue.SaveQuestState(_players[1], Data("sino_01", "step1"));

        (await SavedAsync(_players[0])).Should().BeEquivalentTo([
            Data("sino_01", "step5", ("big", int.MaxValue), ("kills", 5), ("neg", -3)),
            Data("sino_02", "", ("a", 1)),
        ], o => o.WithStrictOrdering());
        (await SavedAsync(_players[1])).Should().BeEquivalentTo([Data("sino_01", "step1")]);
        (await SavedAsync(_players[2])).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Save_ReplacesTheWholeState_RemovedFlagsAndEmptyStatesLeaveNoRowAsync(DatabaseProvider provider)
    {
        _queue.SaveQuestState(_players[0], Data("q", "a", ("x", 1), ("y", 2), ("z", 3)));
        _queue.SaveQuestState(_players[0], Data("q", "b", ("y", 9), ("w", 4)));
        (await SavedAsync(_players[0])).Should().BeEquivalentTo([Data("q", "b", ("w", 4), ("y", 9))]);

        _queue.SaveQuestState(_players[0], Data("q", ""));

        (await SavedAsync(_players[0])).Should().BeEmpty();
        (await _db.PlayerQuests.CountAsync(TestContext.Current.CancellationToken)).Should().Be(0);
        (await _db.PlayerQuestFlags.CountAsync(TestContext.Current.CancellationToken)).Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Save_OfOneQuest_LeavesTheRowsOfTheOthersAndOfRemovedQuestsAsync(DatabaseProvider provider)
    {
        _queue.SaveQuestState(_players[0], Data("kept", "k", ("a", 1)));
        _queue.SaveQuestState(_players[0], Data("removed_quest", "r", ("b", 2)));
        await _queue.FlushAsync();

        _queue.SaveQuestState(_players[0], Data("kept", "k2", ("a", 5)));
        _queue.SaveQuestState(_players[0], Data("kept", ""));
        _queue.SaveQuestState(_players[0], Data("other", "o"));

        (await SavedAsync(_players[0])).Should().BeEquivalentTo([
            Data("other", "o"),
            Data("removed_quest", "r", ("b", 2)),
        ], o => o.WithStrictOrdering());
    }

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Save_OfARenamedQuest_MovesTheRowsOfTheOlderIdsAsync(DatabaseProvider provider)
    {
        _queue.SaveQuestState(_players[0], Data("old_name", "mid", ("n", 2)));
        _queue.SaveQuestState(_players[1], Data("old_name", "mid"));
        await _queue.FlushAsync();

        _queue.SaveQuestState(_players[0], Data("new_name", "mid", ("n", 2)) with { Replaces = ["old_name", "older"] });

        (await SavedAsync(_players[0])).Should().BeEquivalentTo([Data("new_name", "mid", ("n", 2))]);
        (await SavedAsync(_players[1])).Should().BeEquivalentTo([Data("old_name", "mid")], "another player is untouched");
    }

    /// <summary>The step, the item and the yang of a reward are one unit: the database refuses the item, none is written</summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Unit_QuestItemAndGold_WhenTheDatabaseRefusesOne_WritesNoneAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var player = await _db.Players.AsNoTracking().SelectPlayerData().FirstAsync(x => x.Id == _players[0], ct);
        var goldBefore = player.Gold;
        _queue.SaveQuestState(_players[0], Data("q", "before"));
        await _queue.FlushAsync();
        var insertItem = WriteFailures.Matches("INSERT", "Items");
        _writeFailures.When(command => insertItem(command));

        using (_queue.BeginUnit())
        {
            _queue.SaveQuestState(_players[0], Data("q", "after", ("done", 1)));
            _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[0], Count = 1 });
            player.Gold = goldBefore + 1_000;
            _queue.SavePlayer(player);
        }

        await _queue.FlushAsync();
        _queue.DeadLettered.Should().Be(1);
        (await _repository.GetAsync(_players[0])).Should().BeEquivalentTo([Data("q", "before")]);
        (await _db.Players.AsNoTracking().Where(x => x.Id == _players[0]).Select(x => x.Gold).SingleAsync(ct))
            .Should().Be(goldBefore);
        (await _db.Items.CountAsync(ct)).Should().Be(0);
    }

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Unit_QuestItemAndGold_WhenNothingFails_WritesAllAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var player = await _db.Players.AsNoTracking().SelectPlayerData().FirstAsync(x => x.Id == _players[0], ct);
        var goldBefore = player.Gold;

        using (var unit = _queue.BeginUnit())
        {
            _queue.SaveQuestState(_players[0], Data("q", "after", ("done", 1)));
            _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = _players[0], Count = 1 });
            player.Gold = goldBefore + 1_000;
            _queue.SavePlayer(player);
            await unit.CommitAsync();
        }

        (await _repository.GetAsync(_players[0])).Should().BeEquivalentTo([Data("q", "after", ("done", 1))]);
        (await _db.Players.AsNoTracking().Where(x => x.Id == _players[0]).Select(x => x.Gold).SingleAsync(ct))
            .Should().Be(goldBefore + 1_000);
        (await _db.Items.CountAsync(x => x.PlayerId == _players[0], ct)).Should().Be(1);
    }

    /// <summary>A quest write the database refuses while it answers: dead letter, the player is reported, nothing of it is kept</summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task Save_DatabaseRefuses_IsADeadLetter_AndTheLaterSavesOfThatSessionAreDroppedAsync(DatabaseProvider provider)
    {
        var reported = new List<uint>();
        _queue.PlayerDeadLettered += (id, _) => reported.Add(id);
        _queue.SaveQuestState(_players[0], Data("q", "one"));
        await _queue.FlushAsync();
        var insertQuest = WriteFailures.Matches("INSERT", "PlayerQuestFlags");
        _writeFailures.When(command => insertQuest(command));

        _queue.SaveQuestState(_players[0], Data("q", "two", ("a", 1)));
        _queue.SaveQuestState(_players[1], Data("q", "other")); // another player: fine
        await _queue.FlushAsync();
        _writeFailures.Stop();
        _queue.SaveQuestState(_players[0], Data("q", "three")); // the same session, after the dead letter: dropped
        await _queue.FlushAsync();

        reported.Should().Equal(_players[0]);
        (await SavedAsync(_players[0])).Should().BeEquivalentTo([Data("q", "one")]);
        (await SavedAsync(_players[1])).Should().BeEquivalentTo([Data("q", "other")]);
    }

    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task DeletedCharacter_TakesItsQuestStateAlong_AndALateWriteIsRefusedAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        _queue.SaveQuestState(_players[0], Data("q", "s", ("a", 1)));
        _queue.SaveQuestState(_players[1], Data("q", "s", ("a", 1)));
        await _queue.FlushAsync();
        var superseded = new List<uint>();
        _queue.SessionSuperseded += (id, _) => superseded.Add(id);

        await _scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>()
            .DeletePlayerAsync(new PlayerData { Id = _players[0] });

        (await _db.PlayerQuests.CountAsync(x => x.PlayerId == _players[0], ct)).Should().Be(0);
        (await _db.PlayerQuestFlags.CountAsync(x => x.PlayerId == _players[0], ct)).Should().Be(0);
        (await _db.PlayerQuests.CountAsync(x => x.PlayerId == _players[1], ct)).Should().Be(1);
        _queue.SaveQuestState(_players[0], Data("q", "late", ("a", 2))); // a session that still holds the deleted one
        await _queue.FlushAsync();
        superseded.Should().Equal(_players[0]);
        (await _db.PlayerQuests.CountAsync(ct)).Should().Be(1);
    }

    // ---- property: memory equals the database after random operations ----

    private abstract record Op;

    private sealed record SetName(int Player, int Quest, int Name) : Op;

    private sealed record SetFlag(int Player, int Quest, int Flag, int Value) : Op;

    private sealed record AddFlag(int Player, int Quest, int Flag, int Delta) : Op;

    private sealed record Clear(int Player, int Quest, int Flag) : Op;

    private sealed record Reset(int Player, int Quest) : Op;

    private sealed record Transition(int Player, int Quest, int From, int To) : Op;

    private sealed record Flush : Op;

    private sealed record Unit(Op[] Ops) : Op;

    private static readonly Gen<Op> SingleOp = Gen.Frequency<Op>(
        (3, Gen.Select(Gen.Int[0, 1], Gen.Int[0, 2], Gen.Int[0, 3], (p, q, n) => (Op)new SetName(p, q, n))),
        (6, Gen.Select(Gen.Int[0, 1], Gen.Int[0, 2], Gen.Int[0, 5], Gen.Int[-3, 3],
            (p, q, f, v) => (Op)new SetFlag(p, q, f, v))),
        (4, Gen.Select(Gen.Int[0, 1], Gen.Int[0, 2], Gen.Int[0, 5], Gen.Int[-2, 4],
            (p, q, f, d) => (Op)new AddFlag(p, q, f, d))),
        (2, Gen.Select(Gen.Int[0, 1], Gen.Int[0, 2], Gen.Int[0, 5], (p, q, f) => (Op)new Clear(p, q, f))),
        (1, Gen.Select(Gen.Int[0, 1], Gen.Int[0, 2], (p, q) => (Op)new Reset(p, q))),
        (3, Gen.Select(Gen.Int[0, 1], Gen.Int[0, 2], Gen.Int[0, 3], Gen.Int[0, 3],
            (p, q, a, b) => (Op)new Transition(p, q, a, b))));

    private static readonly Gen<Op> AnyOp = Gen.Frequency<Op>(
        (14, SingleOp),
        (2, Gen.Const<Op>(new Flush())),
        (2, SingleOp.Array[1, 4].Select(x => (Op)new Unit(x))));

    private static readonly string[] Names = ["", "s1", "s2", "s3"];

    /// <summary>
    /// 2 players with 3 quests each, random changes (single, in units, with a flush now and then): after every flush
    /// and at the end the database holds exactly what the memory has, and nothing a quest set to 0 or to empty
    /// </summary>
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task RandomOperations_MemoryEqualsTheDatabaseAsync(DatabaseProvider provider)
    {
        await AnyOp.Array[1, 40].SampleAsync(async ops =>
        {
            await _db.PlayerQuestFlags.ExecuteDeleteAsync();
            await _db.PlayerQuests.ExecuteDeleteAsync();
            var budgets = new[] { new QuestFlagBudget(), new QuestFlagBudget() };
            var states = Enumerable.Range(0, 2).Select(p => Enumerable.Range(0, 3).Select(q =>
            {
                var state = new QuestState($"q{q}", budgets[p]);
                var player = _players[p];
                state.Changed += s => _queue.SaveQuestState(player, s.ToData());
                return state;
            }).ToArray()).ToArray();

            foreach (var op in ops) await ApplyAsync(op, states);

            await AssertSameAsync(states);
        }, iter: provider == DatabaseProvider.SQLITE ? 150 : 15, threads: 1, writeLine: TestContext.Current.TestOutputHelper!.WriteLine);
    }

    private async Task ApplyAsync(Op op, QuestState[][] states)
    {
        switch (op)
        {
            case Flush:
                await AssertSameAsync(states);
                break;
            case Unit unit:
                using (_queue.BeginUnit())
                {
                    foreach (var inner in unit.Ops) await ApplyAsync(inner, states);
                }

                break;
            case SetName x:
                states[x.Player][x.Quest].SetName(Names[x.Name]);
                break;
            case SetFlag x:
                states[x.Player][x.Quest].TrySetFlag($"f{x.Flag}", x.Value);
                break;
            case AddFlag x:
                // adds 0 or more flags: a limit may stop it, which is not a failure of the property
                var state = states[x.Player][x.Quest];
                var value = state.GetFlag($"f{x.Flag}") + x.Delta;
                state.TrySetFlag($"f{x.Flag}", value);
                break;
            case Clear x:
                states[x.Player][x.Quest].ClearFlag($"f{x.Flag}");
                break;
            case Reset x:
                states[x.Player][x.Quest].Reset();
                break;
            case Transition x:
                states[x.Player][x.Quest].TryTransition(Names[x.From], Names[x.To]);
                break;
        }
    }

    private async Task AssertSameAsync(QuestState[][] states)
    {
        for (var p = 0; p < states.Length; p++)
        {
            var expected = states[p].Where(x => !x.IsEmpty)
                .Select(x => x.ToData()).Select(x => x with { Flags = [.. x.Flags.OrderBy(f => f.Key, StringComparer.Ordinal)] })
                .OrderBy(x => x.QuestId, StringComparer.Ordinal).ToArray();
            (await SavedAsync(_players[p])).Should().BeEquivalentTo(expected, o => o.WithStrictOrdering(),
                $"player {p} after the changes were flushed");
        }
    }

    [Fact]
    public async Task Poison_IsRefusedBeforeTheQueue_ForAFlagNameThatDoesNotFitTheColumnAsync()
    {
        // the state class is what keeps names inside the 32 characters of the column: a name over it never gets here
        var state = new QuestState("q");

        state.Invoking(x => x.SetFlag(new string('a', 33), 1)).Should().Throw<ArgumentException>();
        await _queue.FlushAsync();
        _queue.DeadLettered.Should().Be(0);
    }
}
