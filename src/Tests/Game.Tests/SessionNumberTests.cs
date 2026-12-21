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
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Extensions;
using QuantumCore.Tests;
using QuantumCore.API.Game.Skills;

#pragma warning disable CA2000 // a session lives as long as its test; the gate is released by the test
#pragma warning disable VSTHRD003 // the queue's own loop
#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>
/// Session numbers (ADR-003): the database only takes the writes of a character from the session that selected it
/// last, with one core or several (two queues over one database). On all three providers.
/// </summary>
public class SessionNumberTests(TestDatabases databases) : IAsyncLifetime
{
    private const uint VNUM = 27001;
    private readonly WriteFailures _gate = new();
    private readonly CommitHook _commits = new();
    private readonly List<(uint, long)> _superseded = [];
    private readonly List<(uint, long)> _deadLettered = [];
    private ServiceProvider _services = null!;
    private AsyncServiceScope _scope;
    private GameDbContext _db = null!;
    private WriteBehindQueue _queue = null!; // core A
    private WriteBehindQueue _other = null!; // core B, the same database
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
            .AddSingleton<IInterceptor>(_gate)
            .AddSingleton<IInterceptor>(_commits)
            .BuildServiceProvider();
        _queue = _services.GetRequiredService<WriteBehindQueue>();
        _other = new WriteBehindQueue(_services.GetRequiredService<IServiceScopeFactory>(),
            _services.GetRequiredService<ILogger<WriteBehindQueue>>());
        foreach (var queue in new[] { _queue, _other })
        {
            queue.RetryBaseDelay = TimeSpan.FromMilliseconds(1);
            queue.SessionSuperseded += (id, number) => { lock (_superseded) _superseded.Add((id, number)); };
            queue.PlayerDeadLettered += (id, number) => { lock (_deadLettered) _deadLettered.Add((id, number)); };
        }

        _scope = _services.CreateAsyncScope();
        _db = _scope.ServiceProvider.GetRequiredService<GameDbContext>();
        await _db.Database.MigrateAsync(TestContext.Current.CancellationToken);
        var repository = _scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>();
        for (var i = 0; i < 3; i++)
        {
            await repository.CreateAsync(new PlayerData { AccountId = Guid.NewGuid(), Name = $"Player{i}" });
        }

        _players = await _db.Players.AsNoTracking().OrderBy(x => x.Id).Where(x => x.Name.StartsWith("Player"))
            .Select(x => x.Id).ToArrayAsync(TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_services is null) return; // skipped before the database was built (no Docker)
        _gate.Stop();
        _other.Dispose();
        _queue.Dispose();
        await _db.DisposeAsync();
        await _scope.DisposeAsync();
        await _services.DisposeAsync();
    }

    /// <summary>Character select on a core: the number goes up in the database and the session is bound to it</summary>
    private async Task<PlayerSession> SelectAsync(WriteBehindQueue core, uint player)
    {
        await using var scope = _services.CreateAsyncScope();
        var number = await scope.ServiceProvider.GetRequiredService<IDbPlayerRepository>().BeginSessionAsync(player);
        var session = new PlayerSession(core);
        session.Bind(player, number);
        return session;
    }

    /// <summary>Another core selects the character, as far as the database knows (no queue involved)</summary>
    private async Task BumpAsync(uint player)
    {
        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<GameDbContext>().Players.Where(x => x.Id == player)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.SessionNumber, p => p.SessionNumber + 1));
    }

    private async Task<PlayerData> PlayerAsync(uint id, uint gold)
    {
        var player = await _db.Players.AsNoTracking().SelectPlayerData()
            .FirstAsync(x => x.Id == id, TestContext.Current.CancellationToken);
        player.Gold = gold;
        return player;
    }

    private Task<uint> GoldAsync(uint id) => _db.Players.AsNoTracking().Where(x => x.Id == id).Select(x => x.Gold)
        .SingleAsync(TestContext.Current.CancellationToken);

    /// <summary>The consumer stops at its next database command until the returned action is called</summary>
    private async Task<Action> HoldTheConsumerAsync(WriteBehindQueue queue)
    {
        var filler = await PlayerAsync(_players[2], 1); // read before the gate is armed: its own commands pass it
        using var entered = new ManualResetEventSlim();
        var release = new ManualResetEventSlim();
        var armed = 1;
        _gate.When(_ =>
        {
            if (Interlocked.Exchange(ref armed, 0) == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(30));
            }

            return false;
        });
        queue.SavePlayer(filler); // the first batch: the consumer waits inside it
        var held = await Task.Run(() => entered.Wait(TimeSpan.FromSeconds(30)), TestContext.Current.CancellationToken);
        held.Should().BeTrue("the consumer reached the gate");
        return () =>
        {
            release.Set();
            _gate.Stop();
        };
    }

    private async Task<bool> NothingOfAsync(uint id)
    {
        var ct = TestContext.Current.CancellationToken;
        return !await _db.Items.AsNoTracking().AnyAsync(x => x.PlayerId == id, ct) &&
               !await _db.PlayerAffects.AsNoTracking().AnyAsync(x => x.PlayerId == id, ct) &&
               !await _db.PlayerSkills.AsNoTracking().AnyAsync(x => x.PlayerId == id, ct) &&
               !await _db.PlayerQuickSlots.AsNoTracking().AnyAsync(x => x.PlayerId == id, ct);
    }

    // Two cores over one database: the character was selected on the other core after this one, so everything this
    // one still writes of it (character, items, affects, skills, bar) is refused, whichever kind of change it is
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task TheOldSessionOfAnotherCore_WritesNothingOfTheCharacterAsync(DatabaseProvider provider)
    {
        var p = _players[0];
        var old = await SelectAsync(_queue, p);
        var current = await SelectAsync(_other, p);
        old.Number.Should().Be(1);
        current.Number.Should().Be(2);

        var release = await HoldTheConsumerAsync(_queue); // all the changes below reach one batch
        _queue.SavePlayer(await PlayerAsync(p, 999), old);
        _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 3 }, old);
        _queue.SaveAffects(p, [new AffectData(1, 2, 3, 4, 5, 6)], old);
        _queue.SaveSkill(new Skill { PlayerId = p, SkillId = ESkill.LEADERSHIP, Level = (ESkillLevel)5 }, old);
        var bar = _queue.SaveQuickSlotsCommittedAsync(p, [new QuickSlotData { Type = 1, Position = 3 }], old);
        release();

        await bar.Awaiting(x => x).Should().ThrowAsync<DeadLetterException>();
        await _queue.FlushAsync();
        (await GoldAsync(p)).Should().Be(0);
        (await NothingOfAsync(p)).Should().BeTrue();
        _queue.StaleRefused.Should().BeGreaterThan(0);
        _queue.DeadLettered.Should().Be(0, "a refused session is not a dead letter of the database");
        _superseded.Should().Contain((p, 1L));

        // the session that holds the character writes, in the same queue or in the other
        await _other.SavePlayerCommittedAsync(await PlayerAsync(p, 555), current);
        (await GoldAsync(p)).Should().Be(555);
    }

    // A mixed batch: the others write; a unit of two players with an old one is all or nothing
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task AMixedBatch_OnlyTheOldUnitIsRefused_AUnitOfTwoPlayersIsAllOrNothingAsync(DatabaseProvider provider)
    {
        var (a, b) = (_players[0], _players[1]);
        var oldA = await SelectAsync(_queue, a);
        await SelectAsync(_other, a); // another core took A
        var currentB = await SelectAsync(_queue, b);

        var release = await HoldTheConsumerAsync(_queue);
        _queue.SavePlayer(await PlayerAsync(b, 5), currentB); // B: fine
        _queue.SavePlayer(await PlayerAsync(a, 9), oldA); // A: old
        using (_queue.BeginUnit()) // a trade: the old A and the current B, together
        {
            _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = a, Count = 1 }, oldA);
            _queue.SavePlayer(await PlayerAsync(b, 6), currentB);
        }

        // B's memory already has the trade: what B changes after it in this batch is not written either
        _queue.SavePlayer(await PlayerAsync(b, 7), currentB);

        release();
        await _queue.FlushAsync();

        (await GoldAsync(b)).Should().Be(5, "what B had before the trade was written, the trade and what came after it were not");
        (await GoldAsync(a)).Should().Be(0);
        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == a, TestContext.Current.CancellationToken))
            .Should().Be(0);
        _deadLettered.Should().Contain((b, currentB.Number), "memory of B has the refused trade: its session leaves");
        _superseded.Should().Contain((a, oldA.Number));
    }

    // The entity of an older selection, in the same process, writes late: refused, and the entity that replaced it
    // is not blocked by that refusal (nor does the late write take the new number)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ALateWriteOfTheOldEntity_InTheSameProcess_IsRefused_TheNewOneKeepsWritingAsync(DatabaseProvider provider)
    {
        var p = _players[0];
        var old = await SelectAsync(_queue, p);
        var current = await SelectAsync(_queue, p); // the same core selects it again

        _queue.SavePlayer(await PlayerAsync(p, 111), old);
        await _queue.FlushAsync();
        (await GoldAsync(p)).Should().Be(0);
        _superseded.Should().Contain((p, old.Number));

        await _queue.SavePlayerCommittedAsync(await PlayerAsync(p, 222), current); // after the refusal of the old one
        (await GoldAsync(p)).Should().Be(222);

        // a change without a session of its own (a GM command) goes with the latest session of the core
        var item = new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 2 };
        await _queue.SaveItemCommittedAsync(item);
        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == p, TestContext.Current.CancellationToken))
            .Should().Be(1);
    }

    // Several selects at once (two logins racing): the numbers differ and only the last writes
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task SimultaneousSelects_GetDifferentNumbers_OnlyTheLastWritesAsync(DatabaseProvider provider)
    {
        var p = _players[0];
        var sessions = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(() => SelectAsync(_queue, p))));
        sessions.Select(x => x.Number).Order().Should().Equal(1L, 2, 3, 4, 5, 6);

        foreach (var session in sessions)
        {
            _queue.SavePlayer(await PlayerAsync(p, (uint)session.Number * 10), session);
        }

        await _queue.FlushAsync();
        (await GoldAsync(p)).Should().Be(60, "the session with the last number is the only one that wrote");
    }

    // A transient failure repeats the batch; the repetition does not refuse the session that is right
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ARepeatedBatch_AfterATransientFailure_DoesNotRefuseTheRightSessionAsync(DatabaseProvider provider)
    {
        var p = _players[0];
        var session = await SelectAsync(_queue, p);
        var insertsItem = WriteFailures.Matches("INSERT", "Items");
        var failures = 2;
        _gate.When(command => insertsItem(command) && Interlocked.Decrement(ref failures) >= 0);

        await _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 4 }, session);

        failures.Should().BeLessThan(0, "the batch failed and was repeated");
        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == p, TestContext.Current.CancellationToken))
            .Should().Be(1);
        _queue.StaleRefused.Should().Be(0);
        _queue.DeadLettered.Should().Be(0);
    }

    // The connection is lost during the commit and the character is selected elsewhere before the repetition: the
    // first attempt may have written, so the item must stay held (not the DeadLetterException that puts it back)
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ARefusedRepetition_AfterALostCommit_IsNotKnownToHaveWrittenNothingAsync(DatabaseProvider provider)
    {
        var p = _players[0];
        var session = await SelectAsync(_queue, p);
        _commits.After = async () =>
        {
            // the character is selected on the other core, after the commit landed (not through the repository: its
            // flush would wait for the consumer, which is in here)
            await BumpAsync(p);
            throw new IOException("connection lost");
        };

        var item = new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 4 };
        var save = () => _queue.SaveItemCommittedAsync(item, session);
        await save.Should().ThrowExactlyAsync<WriteOutcomeUnknownException>();

        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == p, TestContext.Current.CancellationToken))
            .Should().Be(1, "the first attempt did write");
        _superseded.Should().Contain((p, session.Number));
    }

    // Two waiting writes of one session in a batch whose commit was lost: the number goes up, the retries run out
    // and the units go one by one. The second one is discarded behind the first, and is as unknown as it
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task TwoWaitingWrites_AfterALostCommitAndSpentRetries_AreBothNotKnownAsync(DatabaseProvider provider)
    {
        var (p, other) = (_players[0], _players[1]);
        var session = await SelectAsync(_queue, p);
        var insertsItem = WriteFailures.Matches("INSERT", "Items");
        var updatesItem = WriteFailures.Matches("UPDATE", "Items"); // the other character's item is there after the first attempt
        var commits = 0;
        Func<Task>? lose = null;
        lose = async () =>
        {
            if (commits++ == 0)
            {
                _commits.After = lose; // the batch that holds the consumer, not this one
                return;
            }

            await BumpAsync(p);
            _gate.When(c => insertsItem(c) || updatesItem(c)); // from now on the batch fails whatever it holds of another character
            throw new IOException("connection lost");
        };
        _commits.After = lose;

        var release = await HoldTheConsumerAsync(_queue);
        var first = _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 1 }, session);
        var second = _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 2 }, session);
        _queue.SaveItem(new ItemInstance { ItemId = VNUM, PlayerId = other, Count = 1 });
        release();

        await first.Awaiting(x => x).Should().ThrowExactlyAsync<WriteOutcomeUnknownException>();
        await second.Awaiting(x => x).Should().ThrowExactlyAsync<WriteOutcomeUnknownException>();
    }

    // The rows of the batch's characters stay locked until it commits: a character select on another core waits
    // for the write it would have been ahead of, and the write is visible when it ends
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ASelectOnAnotherCore_WaitsForTheBatchThatCheckedTheCharacterAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = _players[0];
        var session = await SelectAsync(_queue, p);
        var insertsItem = WriteFailures.Matches("INSERT", "Items");
        using var inside = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        _gate.When(command =>
        {
            if (insertsItem(command))
            {
                inside.Set(); // after the check of the batch, before its commit
                release.Wait(TimeSpan.FromSeconds(30));
            }

            return false;
        });

        try
        {
#pragma warning disable CA2025 // the select ends before the scope: a failed assertion is the only way out
            var save = _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 1 }, session);
            await Task.Run(() => inside.Wait(TimeSpan.FromSeconds(30), ct), ct);

            await using var scope = _services.CreateAsyncScope();
            var repository = new DbPlayerRepository(scope.ServiceProvider.GetRequiredService<GameDbContext>(), _other);
            var select = Task.Run(() => repository.BeginSessionAsync(p), ct);
            var finished = await Task.WhenAny(select, Task.Delay(TimeSpan.FromSeconds(1), ct));
            finished.Should().NotBeSameAs(select, "the character is locked by the batch that is committing");

            release.Set();
            _gate.Stop();
            await save;
            (await select).Should().Be(session.Number + 1);
            (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == p, ct)).Should().Be(1);
#pragma warning restore CA2025
        }
        finally
        {
            release.Set();
        }
    }

    // A GM command writes with no session of its own: the owner's latest session of this core, else 0, which only
    // passes for a character that was never selected
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task AWriteWithNoSession_UsesTheOwnersSessionInThisCore_ElseZeroAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var (online, offline, never) = (_players[0], _players[1], _players[2]);
        using var online1 = await SelectAsync(_queue, online);
        var left = await SelectAsync(_queue, offline);
        left.Dispose(); // the player left this core

        await _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = online, Count = 1 });
        await _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = never, Count = 1 });
        var toOffline = () => _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = offline, Count = 1 });
        await toOffline.Should().ThrowExactlyAsync<DeadLetterException>("it names no session that holds the character");

        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == online, ct)).Should().Be(1);
        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == never, ct)).Should().Be(1);
        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == offline, ct)).Should().Be(0);
    }

    // Delete: a character with a live session in this core is not deleted; once the session is gone it is, and a new
    // character is created and written as before
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task DeleteCharacter_WhileItsSessionLives_KeepsItAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = _players[0];
        var repository = new DbPlayerRepository(_db, _queue);
        var data = await PlayerAsync(p, 0);
        var session = await SelectAsync(_queue, p);

        await repository.DeletePlayerAsync(data);

        (await _db.Players.AsNoTracking().AnyAsync(x => x.Id == p, ct)).Should().BeTrue();
        await _queue.SavePlayerCommittedAsync(await PlayerAsync(p, 77), session);
        (await GoldAsync(p)).Should().Be(77, "the session of the character still writes it");

        session.Dispose();
        (await repository.DeletePlayerAsync(data)).Should().BeTrue();
        (await _db.Players.AsNoTracking().AnyAsync(x => x.Id == p, ct)).Should().BeFalse();

        var created = new PlayerData { AccountId = Guid.NewGuid(), Name = "Nova" };
        await repository.CreateAsync(created);
        var again = await SelectAsync(_queue, created.Id);
        await _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = created.Id, Count = 2 }, again);
        (await _db.Items.AsNoTracking().CountAsync(x => x.PlayerId == created.Id, ct)).Should().Be(1);
    }

    // Deleted from another core (no way to know it is playing here): this core's session writes nothing of it, as an
    // old session, and ends; nothing of the character comes back
    [Theory]
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task ADeletedCharacter_ItsSessionInAnotherCoreWritesNothing_AndEndsAsync(DatabaseProvider provider)
    {
        var ct = TestContext.Current.CancellationToken;
        var p = _players[0];
        var old = await SelectAsync(_queue, p);
        await new DbPlayerRepository(_db, _other).DeletePlayerAsync(await PlayerAsync(p, 0));

        var item = () => _queue.SaveItemCommittedAsync(new ItemInstance { ItemId = VNUM, PlayerId = p, Count = 1 }, old);
        await item.Should().ThrowExactlyAsync<DeadLetterException>();
        var player = () => _queue.SavePlayerCommittedAsync(new PlayerData { Id = p, Gold = 5 }, old);
        await player.Should().ThrowExactlyAsync<DeadLetterException>();

        _queue.DeadLettered.Should().Be(0, "a character that is gone is a stale session, not a failing database");
        _superseded.Should().Contain((p, 1L));
        (await _db.Players.AsNoTracking().AnyAsync(x => x.Id == p, ct)).Should().BeFalse();
        (await _db.Items.AsNoTracking().AnyAsync(x => x.PlayerId == p, ct)).Should().BeFalse();
    }

    /// <summary>Runs something after a transaction committed, once, as a connection that fails right after it</summary>
    private sealed class CommitHook : DbTransactionInterceptor
    {
        public Func<Task>? After;

        public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            var after = Interlocked.Exchange(ref After, null);
            if (after is not null) await after();
        }
    }
}
