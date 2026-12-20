using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Skills;
using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Persistence;

/// <summary>
/// Write-behind for players and items (ADR-003). Callers enqueue immutable snapshots and go on; one consumer
/// coalesces what is queued (last write per item <see cref="Guid"/> and per player wins), writes each batch in
/// one transaction and only then updates the cache. FIFO with a single consumer, so batches commit in the order
/// the changes were made: a crash keeps a prefix of the changes, never a later change without an earlier one.
/// Changes made inside <see cref="BeginUnit"/> (gold and item of a shop deal) are never split between batches.
/// A player's affects are written whole (<see cref="SaveAffects"/>), coalesced like the player row; a skill row
/// (<see cref="SaveSkill"/>) is coalesced per player and skill.
/// Stopping the host drains the queue (<see cref="StopAsync"/>); disposing without stopping does not.
/// </summary>
public sealed class WriteBehindQueue : IHostedService, IDisposable
{
    internal const int MAX_BATCH = 256;
    private const int PENDING_WARNING = 10_000;
    private const int MAX_ATTEMPTS = 5;
    private static readonly double[] AloneDelays = [0.2, 1, 2]; // times RetryBaseDelay: 200 ms, 1 s, 2 s
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

    private static readonly Meter Meter = new("QuantumCore:Persistence");
    private static readonly Counter<long> DeadLetterCounter = Meter.CreateCounter<long>("WriteBehindDeadLetters");

    private readonly Channel<Op> _channel = Channel.CreateUnbounded<Op>(new UnboundedChannelOptions { SingleReader = true });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WriteBehindQueue> _logger;
    private readonly CancellationTokenSource _kill = new();
    private readonly Task _loop;
    private readonly AsyncLocal<List<Op>?> _unit = new();
    private readonly ConcurrentDictionary<uint, byte> _deadPlayers = new();
    private long _pending;
    private long _committed;
    private long _deadLettered;
    private int _disposed;

    // Reused by the single consumer
    private readonly Dictionary<Guid, ItemOp> _items = new();
    private readonly Dictionary<uint, PlayerData> _players = new();
    private readonly Dictionary<uint, AffectData[]> _affects = new();
    private readonly Dictionary<(uint, ESkill), Skill> _skills = new();
    private readonly List<Op> _batch = new();
    private readonly List<TaskCompletionSource> _flushes = new();
    private readonly List<Guid> _deleteIds = new();
    private readonly List<Guid> _saveIds = new();
    private readonly List<uint> _playerIds = new();
    private readonly List<uint> _affectPlayerIds = new();

    public WriteBehindQueue(IServiceScopeFactory scopeFactory, ILogger<WriteBehindQueue> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        // Runs from construction, not from StartAsync: code without a host (tools, tests) still gets its writes.
        // The token is read here: a Dispose right after the constructor (a crash at startup) may dispose _kill
        // before the task runs, and _kill.Token would then throw ObjectDisposedException.
        var kill = _kill.Token;
        _loop = Task.Run(() => RunAsync(kill));
    }

    /// <summary>
    /// A unit of changes that the database could not take while it answered (dead letter). The game server
    /// disconnects these players, so the next login reads them from the database again (the source of truth).
    /// Raised on the consumer thread.
    /// </summary>
    public event Action<uint>? PlayerDeadLettered;

    /// <summary>Changes enqueued and not yet committed</summary>
    public long Pending => Interlocked.Read(ref _pending);

    /// <summary>Changes committed since start, in enqueue order (dead letters count as done)</summary>
    internal long Committed => Interlocked.Read(ref _committed);

    internal long DeadLettered => Interlocked.Read(ref _deadLettered);

    /// <summary>First wait between two attempts of a batch; doubles each time, up to 30 s</summary>
    internal TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

#pragma warning disable VSTHRD003 // the loop was started by this instance
    internal Task Loop => _loop;

    /// <summary>
    /// Until the returned scope is disposed, the changes of this flow (also across awaits) are held and then
    /// queued as one unit, which a batch never splits: both or neither reach the database. Nested calls join
    /// the outer unit.
    /// </summary>
    public UnitScope BeginUnit()
    {
        if (_unit.Value is not null)
        {
            return default;
        }

        _unit.Value = new List<Op>();
        return new UnitScope(this);
    }

    private void EndUnit()
    {
        var ops = _unit.Value;
        _unit.Value = null;
        if (ops is { Count: > 0 })
        {
            Write(new Op(default, null, null, ops.ToArray(), null), ops.Count);
        }
    }

    // Not async: clearing the unit has to reach the caller (an async method would restore its AsyncLocal)
    private Task EndUnitCommittedAsync()
    {
        var ops = _unit.Value;
        _unit.Value = null;
        return ops is { Count: > 0 }
            ? EnqueueCommittedAsync(new Op(default, null, null, ops.ToArray(), null))
            : Task.CompletedTask;
    }

    /// <summary>Inserts or updates the item row (by <see cref="ItemInstance.Id"/>, given one if empty)</summary>
    public void SaveItem(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id == Guid.Empty)
        {
            item.Id = Guid.NewGuid();
        }

        if (_deadPlayers.ContainsKey(item.PlayerId))
        {
            return; // see SavePlayer
        }

        Enqueue(new Op(ItemSave(item), null, null, null, null));
    }

    /// <summary>Deletes the item row; <paramref name="playerId"/> is the owner (whose dead letter discards it)</summary>
    public void DeleteItem(Guid id, uint playerId)
    {
        Enqueue(new Op(ItemDelete(id, playerId), null, null, null, null));
    }

    /// <summary>
    /// Like <see cref="SaveItem"/>, but completes when the row is committed and throws if it was dead-lettered.
    /// For changes others can see right away (an item on the ground). Inside <see cref="BeginUnit"/> it only
    /// joins the unit.
    /// </summary>
    public Task SaveItemCommittedAsync(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id == Guid.Empty)
        {
            item.Id = Guid.NewGuid();
        }

        return EnqueueCommittedAsync(new Op(ItemSave(item), null, null, null, null));
    }

    /// <summary>Like <see cref="DeleteItem"/>, but as <see cref="SaveItemCommittedAsync"/></summary>
    public Task DeleteItemCommittedAsync(Guid id, uint playerId) => EnqueueCommittedAsync(new Op(ItemDelete(id, playerId), null, null, null, null));

    /// <summary>
    /// Like <see cref="SavePlayer"/>, but completes when the row is committed and throws if it was dead-lettered
    /// or discarded (the player was dead-lettered before). For gold others can see right away (on the ground).
    /// </summary>
    public Task SavePlayerCommittedAsync(PlayerData player)
    {
        ArgumentNullException.ThrowIfNull(player);
        return EnqueueCommittedAsync(new Op(default, player.Clone(), null, null, null));
    }

    private static ItemOp ItemSave(ItemInstance item)
    {
        // Refused here, on the caller: in the batch it would poison the other changes
        if (item.Sockets is not { Length: ItemInstance.SOCKET_COUNT } ||
            item.Attributes is not { Length: ItemInstance.ATTRIBUTE_COUNT })
        {
            throw new ArgumentException(
                $"An item has {ItemInstance.SOCKET_COUNT} sockets and {ItemInstance.ATTRIBUTE_COUNT} bonuses",
                nameof(item));
        }

        // Copies the slots: the item may change again before the batch is written
        return new ItemOp(false, item.Id, item.PlayerId, item.ItemId, item.Window, item.Position, item.Count,
            [.. item.Sockets], [.. item.Attributes]);
    }

    private static ItemOp ItemDelete(Guid id, uint playerId) => new(true, id, playerId, 0, default, 0, 0, [], []);

    private async Task EnqueueCommittedAsync(Op op)
    {
        if (_unit.Value is { } unit)
        {
            unit.Add(op);
            return;
        }

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Add(ref _pending, Count(op));
        if (!_channel.Writer.TryWrite(op with { Done = done }))
        {
            Interlocked.Add(ref _pending, -Count(op));
            throw new WriteBehindStoppedException("Write-behind already stopped");
        }

        await Task.WhenAny(done.Task, _loop);
        if (!done.Task.IsCompleted)
        {
            // only a loop that failed (a bug): a killed one fails what it did not commit (FailUncommitted)
            throw new InvalidOperationException("Write-behind failed before the change was committed");
        }

        // throws DeadLetterException if dead-lettered, WriteBehindStoppedException if killed before the commit
        await done.Task;
    }

    /// <summary>Updates the player row with a copy of <paramref name="player"/> as it is now</summary>
    public void SavePlayer(PlayerData player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (_deadPlayers.ContainsKey(player.Id))
        {
            // Dead-lettered: what is in memory includes a change the database refused; the next login reads
            // the database again (ForgetDeadLetter), so nothing of this session is written any more.
            return;
        }

        Enqueue(new Op(default, player.Clone(), null, null, null));
    }

    /// <summary>
    /// Replaces the player's saved affects with <paramref name="affects"/> (all of them, as they are now; the array
    /// is kept, so pass a new one). No I/O: safe in the tick. Discarded once the player is dead-lettered, as
    /// <see cref="SavePlayer"/>.
    /// </summary>
    public void SaveAffects(uint playerId, AffectData[] affects)
    {
        ArgumentNullException.ThrowIfNull(affects);
        if (_deadPlayers.ContainsKey(playerId))
        {
            return;
        }

        Enqueue(new Op(default, null, null, null, null, new AffectsOp(playerId, affects)));
    }

    /// <summary>
    /// Inserts or updates the skill's row (by player and skill) with a copy of it as it is now. No I/O: safe in the
    /// tick. Discarded once the player is dead-lettered, as <see cref="SavePlayer"/>.
    /// </summary>
    public void SaveSkill(Skill skill)
    {
        ArgumentNullException.ThrowIfNull(skill);
        if (_deadPlayers.ContainsKey(skill.PlayerId))
        {
            return;
        }

        Enqueue(new Op(default, null, null, null, null, Skill: new Skill
        {
            PlayerId = skill.PlayerId, SkillId = skill.SkillId, MasterType = skill.MasterType, Level = skill.Level,
            NextReadTime = skill.NextReadTime, ReadsRequired = skill.ReadsRequired,
        }));
    }

    /// <summary>A new session of the player loaded it from the database: its changes are written again</summary>
    public void ForgetDeadLetter(uint playerId) => _deadPlayers.TryRemove(playerId, out _);

    /// <summary>Completes when everything enqueued before the call is committed (or the queue was killed)</summary>
    public Task FlushAsync()
    {
        if (Pending == 0 || _loop.IsCompleted)
        {
            return Task.CompletedTask;
        }

        var flush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_channel.Writer.TryWrite(new Op(default, null, flush, null, null)))
        {
            return Task.CompletedTask; // stopped: nothing more will be committed
        }

        return Task.WhenAny(flush.Task, _loop);
    }
#pragma warning restore VSTHRD003

    private void Enqueue(in Op op)
    {
        if (_unit.Value is { } unit)
        {
            unit.Add(op);
            return;
        }

        Write(op, 1);
    }

    private void Write(in Op op, int changes)
    {
        var pending = Interlocked.Add(ref _pending, changes);
        if (!_channel.Writer.TryWrite(op))
        {
            Interlocked.Add(ref _pending, -changes);
            _logger.LogCritical("Write-behind already stopped: {Changes} changes were not saved", changes);
            return;
        }

        // ponytail: only a warning; refuse logins and trades above a pending limit if the database falls behind
        if (pending / PENDING_WARNING != (pending - changes) / PENDING_WARNING)
        {
            _logger.LogWarning("Write-behind is {Pending} changes behind the database", pending);
        }
    }

    private static int Count(in Op op) => op.Unit?.Length ?? 1;

    private static void Coalesce(in Op op, Dictionary<Guid, ItemOp> items, Dictionary<uint, PlayerData> players,
        Dictionary<uint, AffectData[]> affects, Dictionary<(uint, ESkill), Skill> skills)
    {
        if (op.Unit is not null)
        {
            foreach (var inner in op.Unit)
            {
                Coalesce(inner, items, players, affects, skills);
            }
        }
        else if (op.Affects is not null)
        {
            affects[op.Affects.PlayerId] = op.Affects.Rows;
        }
        else if (op.Skill is not null)
        {
            skills[(op.Skill.PlayerId, op.Skill.SkillId)] = op.Skill;
        }
        else if (op.Player is not null)
        {
            players[op.Player.Id] = op.Player;
        }
        else
        {
            items[op.Item.Id] = op.Item;
        }
    }

    private async Task RunAsync(CancellationToken token)
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync(token))
            {
                var count = 0;
                while (count < MAX_BATCH && reader.TryRead(out var op))
                {
                    if (op.Flush is not null)
                    {
                        _flushes.Add(op.Flush);
                        continue;
                    }

                    count += Count(op);
                    if (IsDead(op))
                    {
                        await DiscardAsync(op);
                        continue;
                    }

                    Coalesce(op, _items, _players, _affects, _skills);
                    _batch.Add(op);
                }

                await WriteWithRetryAsync(token);
                // No await between the commit and these: a batch is either committed and counted or neither
                Interlocked.Add(ref _committed, count);
                Interlocked.Add(ref _pending, -count);
                foreach (var op in _batch)
                {
                    op.Done?.TrySetResult(); // no-op for the dead-lettered ones, already failed
                }

                foreach (var flush in _flushes)
                {
                    flush.TrySetResult();
                }

                _items.Clear();
                _players.Clear();
                _affects.Clear();
                _skills.Clear();
                _batch.Clear();
                _flushes.Clear();
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // killed: what was not committed is lost, the open transaction rolls back
            FailUncommitted(reader);
        }
    }

    /// <summary>
    /// Killed: a change whose Done is not set yet was not committed (each commit sets it at once, also unit by
    /// unit), so its caller can undo it for sure instead of guessing whether the row was written (S1-102)
    /// </summary>
    private void FailUncommitted(ChannelReader<Op> reader)
    {
        foreach (var op in _batch)
        {
            op.Done?.TrySetException(Stopped());
        }

        while (reader.TryRead(out var op))
        {
            op.Done?.TrySetException(Stopped());
        }

        static WriteBehindStoppedException Stopped() => new("Write-behind stopped before the change was committed");
    }

    /// <summary>
    /// The whole batch up to 5 times; then, while the database answers <c>SELECT 1</c>, each unit alone, and a
    /// unit that still fails is a dead letter; while it does not answer, the batch waits (nobody disconnected).
    /// </summary>
    private async Task WriteWithRetryAsync(CancellationToken token)
    {
        if (_items.Count == 0 && _players.Count == 0 && _affects.Count == 0 && _skills.Count == 0)
        {
            return;
        }

        for (var attempt = 1;; attempt++)
        {
            try
            {
                await WriteBatchAsync(_items, _players, _affects, _skills, token);
                return;
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                _logger.LogError(e, "Write-behind batch of {Items} items and {Players} players failed (attempt {Attempt})",
                    _items.Count, _players.Count, attempt);
                if (attempt >= MAX_ATTEMPTS && await DatabaseAnswersAsync(token))
                {
                    await WriteUnitsAloneAsync(token);
                    return;
                }

                await Task.Delay(Delay(attempt), token);
            }
        }
    }

    private TimeSpan Delay(int attempt) =>
        TimeSpan.FromTicks(Math.Min(MaxDelay.Ticks, RetryBaseDelay.Ticks << Math.Min(attempt - 1, 10)));

    /// <summary>
    /// Each unit alone, up to 3 times with a short wait (a passing timeout disconnects nobody); a constraint or
    /// trigger error (<see cref="DbUpdateException"/>) at once. Then, if the database answers, a dead letter.
    /// </summary>
    private async Task WriteUnitsAloneAsync(CancellationToken token)
    {
        foreach (var unit in _batch)
        {
            if (IsDead(unit))
            {
                await DiscardAsync(unit); // a unit before it in this batch was dead-lettered
                continue;
            }

            var items = new Dictionary<Guid, ItemOp>();
            var players = new Dictionary<uint, PlayerData>();
            var affects = new Dictionary<uint, AffectData[]>();
            var skills = new Dictionary<(uint, ESkill), Skill>();
            Coalesce(unit, items, players, affects, skills);
            for (var attempt = 1;; attempt++)
            {
                try
                {
                    await WriteBatchAsync(items, players, affects, skills, token);
                    unit.Done?.TrySetResult(); // committed: a kill before the rest of the batch must not fail it
                    break;
                }
                catch (Exception e) when (!token.IsCancellationRequested)
                {
                    if (e is not DbUpdateException && attempt <= AloneDelays.Length)
                    {
                        await Task.Delay(RetryBaseDelay * AloneDelays[attempt - 1], token);
                        continue;
                    }

                    if (e is DbUpdateException || await DatabaseAnswersAsync(token))
                    {
                        DeadLetter(items, players, affects, skills, e);
                        unit.Done?.TrySetException(new DeadLetterException(
                            "The database refused this change (write-behind dead letter)", e));
                        break;
                    }

                    _logger.LogError(e, "Write-behind: the database does not answer, waiting");
                    await Task.Delay(Delay(MAX_ATTEMPTS + attempt), token);
                }
            }
        }
    }

    /// <summary>A change of a dead-lettered player (also an item it owns or deletes)</summary>
    private bool IsDead(in Op op)
    {
        if (op.Unit is not null)
        {
            foreach (var inner in op.Unit)
            {
                if (IsDead(inner)) return true;
            }

            return false;
        }

        return _deadPlayers.ContainsKey(op.Affects?.PlayerId ?? op.Skill?.PlayerId ?? op.Player?.Id ?? op.Item.PlayerId);
    }

    /// <summary>
    /// Drops a change queued by a player before its dead letter: memory has the refused change in it, so writing
    /// later changes would apply them on top of a database without it (the item stays and the gold comes too).
    /// The other players of a unit (a trade) are dead-lettered with it.
    /// </summary>
    private async Task DiscardAsync(Op op)
    {
        var items = new Dictionary<Guid, ItemOp>();
        var players = new Dictionary<uint, PlayerData>();
        var affects = new Dictionary<uint, AffectData[]>();
        var skills = new Dictionary<(uint, ESkill), Skill>();
        Coalesce(op, items, players, affects, skills);
        _logger.LogError("Write-behind: discarded {Changes} queued changes of a dead-lettered player", Count(op));

        // Like a written batch: a unit is cached before it is committed (ItemExtensions.SetAsync), so its entries
        // can be ahead of the database. Gone before the disconnect, the next login reads the database.
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            if (scope.ServiceProvider.GetService<ICacheManager>()?.Server is { } cache)
            {
                await EvictAsync(cache, items.Keys, players.Values);
            }
        }

        Report(items, players, affects, skills);
        op.Done?.TrySetException(new DeadLetterException(
            "Discarded: a change of this player was refused before (write-behind dead letter)"));
    }

    private async Task<bool> DatabaseAnswersAsync(CancellationToken token)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            await db.Database.ExecuteSqlRawAsync("SELECT 1", timeout.Token);
            return true;
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>
    /// Drops a unit the database refuses while it answers, so it does not stop everybody's saves. Logged with
    /// the changes (ids, vnums, counts, gold; nothing secret); its players are disconnected and nothing more of
    /// their session is written (<see cref="SavePlayer"/>, and the consumer discards what they had queued).
    /// </summary>
    private void DeadLetter(Dictionary<Guid, ItemOp> items, Dictionary<uint, PlayerData> players,
        Dictionary<uint, AffectData[]> affects, Dictionary<(uint, ESkill), Skill> skills, Exception error)
    {
        Interlocked.Increment(ref _deadLettered);
        DeadLetterCounter.Add(1);
        _logger.LogError(error, "Write-behind dead letter, not written: {Changes}",
            string.Join("; ", items.Values.Select(x => x.ToString())
                .Concat(players.Values.Select(x =>
                    $"player {x.Id} gold {x.Gold} level {x.Level} exp {x.Experience} at {x.PositionX},{x.PositionY}"))
                .Concat(affects.Select(x => $"player {x.Key} affects {string.Join(",", x.Value.Select(a => a.Type))}"))
                .Concat(skills.Values.Select(x => $"player {x.PlayerId} skill {x.SkillId} level {x.Level}"))));
        Report(items, players, affects, skills);
    }

    /// <summary>Marks the players of these changes dead-lettered and has them disconnected (once each)</summary>
    private void Report(Dictionary<Guid, ItemOp> items, Dictionary<uint, PlayerData> players,
        Dictionary<uint, AffectData[]> affects, Dictionary<(uint, ESkill), Skill> skills)
    {
        var affected = new HashSet<uint>(players.Keys);
        affected.UnionWith(items.Values.Select(x => x.PlayerId));
        affected.UnionWith(affects.Keys);
        affected.UnionWith(skills.Keys.Select(x => x.Item1));
        affected.Remove(0);
        foreach (var pid in affected)
        {
            if (!_deadPlayers.TryAdd(pid, 0))
            {
                continue;
            }

            try
            {
                PlayerDeadLettered?.Invoke(pid);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Write-behind: disconnecting player {PlayerId} failed", pid);
            }
        }
    }

    private async Task WriteBatchAsync(Dictionary<Guid, ItemOp> items, Dictionary<uint, PlayerData> players,
        Dictionary<uint, AffectData[]> affects, Dictionary<(uint, ESkill), Skill> skills, CancellationToken token)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var cache = scope.ServiceProvider.GetService<ICacheManager>()?.Server;

        _deleteIds.Clear();
        _saveIds.Clear();
        foreach (var (id, op) in items)
        {
            (op.Delete ? _deleteIds : _saveIds).Add(id);
        }

        _playerIds.Clear();
        _playerIds.AddRange(players.Keys);

        // Before the transaction, so a crash between the commit and the cache update leaves a miss (read from
        // the database), never a cached value older or newer than the database
        if (cache is not null)
        {
            await EvictAsync(cache, items.Keys, players.Values);
        }

        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            if (_deleteIds.Count > 0)
            {
                await db.Items.Where(x => _deleteIds.Contains(x.Id)).ExecuteDeleteAsync(token);
            }

            if (_saveIds.Count > 0)
            {
                var existing = (await db.Items.Where(x => _saveIds.Contains(x.Id)).Select(x => x.Id)
                    .ToListAsync(token)).ToHashSet();
                var now = DateTime.UtcNow;
                foreach (var id in _saveIds)
                {
                    var op = items[id];
                    var entity = new Item
                    {
                        Id = id,
                        PlayerId = op.PlayerId,
                        ItemId = op.ItemId, // also updated: refining changes the vnum of the same instance
                        Window = (byte)op.Window,
                        Position = op.Position,
                        Count = op.Count,
                        Socket0 = op.Sockets[0],
                        Socket1 = op.Sockets[1],
                        Socket2 = op.Sockets[2],
                        AttrType0 = op.Attributes[0].Type,
                        AttrValue0 = op.Attributes[0].Value,
                        AttrType1 = op.Attributes[1].Type,
                        AttrValue1 = op.Attributes[1].Value,
                        AttrType2 = op.Attributes[2].Type,
                        AttrValue2 = op.Attributes[2].Value,
                        AttrType3 = op.Attributes[3].Type,
                        AttrValue3 = op.Attributes[3].Value,
                        AttrType4 = op.Attributes[4].Type,
                        AttrValue4 = op.Attributes[4].Value,
                        AttrType5 = op.Attributes[5].Type,
                        AttrValue5 = op.Attributes[5].Value,
                        AttrType6 = op.Attributes[6].Type,
                        AttrValue6 = op.Attributes[6].Value,
                        CreatedAt = now,
                        UpdatedAt = now,
                    };
                    if (existing.Contains(id))
                    {
                        var entry = db.Items.Attach(entity);
                        entry.State = EntityState.Modified;
                        entry.Property(x => x.CreatedAt).IsModified = false;
                    }
                    else
                    {
#pragma warning disable VSTHRD103 // use async overload - no because efcore
                        db.Items.Add(entity);
#pragma warning restore VSTHRD103
                    }
                }
            }

            if (_playerIds.Count > 0)
            {
                var entities = await db.Players.Where(x => _playerIds.Contains(x.Id)).ToListAsync(token);
                foreach (var entity in entities)
                {
                    DbPlayerRepository.CopyTo(players[entity.Id], entity);
                }
            }

            if (affects.Count > 0)
            {
                // the whole set of each player: what is not in it any more (expired, used up, removed) goes
                _affectPlayerIds.Clear();
                _affectPlayerIds.AddRange(affects.Keys);
                await db.PlayerAffects.Where(x => _affectPlayerIds.Contains(x.PlayerId)).ExecuteDeleteAsync(token);
                foreach (var (playerId, rows) in affects)
                {
                    foreach (var row in rows)
                    {
#pragma warning disable VSTHRD103 // use async overload - no because efcore
                        db.PlayerAffects.Add(new PlayerAffect
                        {
                            PlayerId = playerId, Type = row.Type, ApplyOn = row.ApplyOn, Value = row.Value,
                            Flag = row.Flag, Duration = row.Duration, SpCost = row.SpCost,
                        });
#pragma warning restore VSTHRD103
                    }
                }
            }

            if (skills.Count > 0)
            {
                // upsert by player and skill, as DbPlayerSkillsRepository.SavePlayerSkillAsync
                var skillPlayers = skills.Keys.Select(x => x.Item1).Distinct().ToList();
                // no unique index on (player, skill): a repeated row keeps the first, as SavePlayerSkillAsync does
                var rows = new Dictionary<(uint, ESkill), PlayerSkill>();
                foreach (var row in await db.PlayerSkills.Where(x => skillPlayers.Contains(x.PlayerId)).ToListAsync(token))
                {
                    rows.TryAdd((row.PlayerId, (ESkill)row.SkillId), row);
                }

                var now = DateTime.UtcNow;
                foreach (var (key, skill) in skills)
                {
                    if (rows.TryGetValue(key, out var row))
                    {
                        (row.Level, row.MasterType, row.NextReadTime, row.ReadsRequired, row.UpdatedAt) =
                            ((byte)skill.Level, skill.MasterType, skill.NextReadTime, skill.ReadsRequired, now);
                        continue;
                    }

#pragma warning disable VSTHRD103 // use async overload - no because efcore
                    db.PlayerSkills.Add(new PlayerSkill
                    {
                        Id = Guid.NewGuid(), PlayerId = skill.PlayerId, SkillId = (uint)skill.SkillId,
                        MasterType = skill.MasterType, Level = (byte)skill.Level, NextReadTime = skill.NextReadTime,
                        ReadsRequired = skill.ReadsRequired, CreatedAt = now, UpdatedAt = now,
                    });
#pragma warning restore VSTHRD103
                }
            }

            // A new context per batch: a failed batch leaves no Added entity behind for the next one
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(CancellationToken.None); // once committing, commit: the counters follow it
        }

        if (cache is not null)
        {
            // Best effort: the database is the truth, a cache failure never retries nor undoes the batch
            foreach (var id in _saveIds)
            {
                var op = items[id];
                await BestEffortAsync(() => cache.SetAsync("item:" + id, new ItemInstance
                {
                    Id = id, PlayerId = op.PlayerId, ItemId = op.ItemId, Window = op.Window,
                    Position = op.Position, Count = op.Count, Sockets = [.. op.Sockets],
                    Attributes = [.. op.Attributes]
                }));
            }

            foreach (var player in players.Values)
            {
                await BestEffortAsync(() => cache.SetAsync(PlayerKey(player), player));
                await BestEffortAsync(() => cache.SetAsync(AccountSlotKey(player), player));
            }
        }
    }

    private async Task EvictAsync(IRedisStore cache, IEnumerable<Guid> items, IEnumerable<PlayerData> players)
    {
        foreach (var id in items)
        {
            await BestEffortAsync(() => cache.DelAsync("item:" + id));
        }

        foreach (var player in players)
        {
            await BestEffortAsync(() => cache.DelAsync(PlayerKey(player)));
            await BestEffortAsync(() => cache.DelAsync(AccountSlotKey(player)));
        }
    }

    /// <summary>Takes the call, not its task: a store that throws at the call, before any task exists, is caught too</summary>
    private async Task BestEffortAsync<T>(Func<ValueTask<T>> cacheCall)
    {
        try
        {
            await cacheCall();
        }
        catch (Exception e)
        {
            // ponytail: one warning per key; a cache outage logs a lot, add a rate limit if it ever matters
            _logger.LogWarning(e, "Write-behind: cache update failed, the database is unaffected");
        }
    }

    // Same keys as Game.Caching.CachePlayerRepository
    private static string PlayerKey(PlayerData player) => $"player:{player.Id}";
    private static string AccountSlotKey(PlayerData player) => $"players:{player.AccountId}:{player.Slot}";

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Drains the queue; if the host's shutdown timeout ends first, what is left is lost (logged)</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Writer.TryComplete();
        try
        {
            await _loop.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _logger.LogCritical("Shutdown timeout: {Pending} changes were not written to the database", Pending);
            try
            {
                await _kill.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
                // Dispose already killed the loop (it cancels before it disposes)
            }
        }
    }

    /// <summary>Stops at once without draining (as if the process died); <see cref="StopAsync"/> drains</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _channel.Writer.TryComplete();
        _kill.Cancel();
        _kill.Dispose();
    }

    /// <summary>Ends a <see cref="BeginUnit"/>: its changes are queued together</summary>
    public readonly record struct UnitScope : IDisposable
    {
        private readonly WriteBehindQueue? _queue;

        internal UnitScope(WriteBehindQueue queue) => _queue = queue;

        /// <summary>
        /// Ends the unit now and completes when all of it is committed; throws <see cref="DeadLetterException"/>
        /// if it was refused (then none of it is written). Inside another unit it only joins that one.
        /// </summary>
        public Task CommitAsync() => _queue?.EndUnitCommittedAsync() ?? Task.CompletedTask;

        public void Dispose() => _queue?.EndUnit();
    }

    private readonly record struct ItemOp(
        bool Delete,
        Guid Id,
        uint PlayerId,
        uint ItemId,
        WindowType Window,
        uint Position,
        byte Count,
        int[] Sockets,
        ItemAttribute[] Attributes);

    /// <summary>All the affects of a player, replacing the saved ones</summary>
    private sealed record AffectsOp(uint PlayerId, AffectData[] Rows);

    /// <summary>One change, a flush marker, or a unit of changes; <c>Done</c> completes when it is committed</summary>
    private readonly record struct Op(
        ItemOp Item,
        PlayerData? Player,
        TaskCompletionSource? Flush,
        Op[]? Unit,
        TaskCompletionSource? Done,
        AffectsOp? Affects = null,
        Skill? Skill = null);
}
