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
/// (<see cref="SaveSkill"/>) is coalesced per player and skill, a player's quick slots
/// (<see cref="SaveQuickSlotsCommittedAsync"/>) whole, like the affects.
/// Every change carries the character and the session number of whoever wrote it (<see cref="PlayerSession"/>):
/// the batch's transaction first locks the rows of those characters and reads their number, and a change of a
/// session older than the database's is refused, so a core that holds a character that was selected again since
/// (here or in another core) writes nothing of it. A unit with a refused change is refused whole.
/// Stopping the host drains the queue (<see cref="StopAsync"/>); disposing without stopping does not.
/// </summary>
public sealed partial class WriteBehindQueue : IHostedService, IDisposable
{
    internal const int MAX_BATCH = 256;
    private const int PENDING_WARNING = 10_000;
    private const int MAX_ATTEMPTS = 5;
    private static readonly double[] AloneDelays = [0.2, 1, 2]; // times RetryBaseDelay: 200 ms, 1 s, 2 s
    private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

    private static readonly Meter Meter = new("QuantumCore:Persistence");
    private static readonly Counter<long> DeadLetterCounter = Meter.CreateCounter<long>("WriteBehindDeadLetters");
    private static readonly Counter<long> StaleSessionCounter = Meter.CreateCounter<long>("WriteBehindStaleSessionWrites");

    private readonly Channel<Op> _channel = Channel.CreateUnbounded<Op>(new UnboundedChannelOptions { SingleReader = true });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WriteBehindQueue> _logger;
    private readonly CancellationTokenSource _kill = new();
    private readonly Task _loop;
    private readonly AsyncLocal<List<Op>?> _unit = new();
    // (player, session number): the refusal of an old session never blocks the one that replaced it
    private readonly ConcurrentDictionary<(uint, long), byte> _deadPlayers = new();
    private readonly ConcurrentDictionary<uint, PlayerSession> _current = new(); // the latest session of each player in this core
    private long _pending;
    private long _committed;
    private long _deadLettered;
    private long _staleRefused;
    private int _disposed;
    private volatile bool _stopping; // StopAsync or Dispose began: nothing new is taken

    // Reused by the single consumer
    private readonly Changes _changes = new();
    private readonly Op[] _single = new Op[1];
    private readonly List<Op> _batch = new();
    private readonly List<TaskCompletionSource> _flushes = new();
    private readonly List<Guid> _deleteIds = new();
    private readonly List<Guid> _saveIds = new();
    private readonly List<uint> _playerIds = new();
    private readonly List<uint> _affectPlayerIds = new();
    private readonly List<uint> _quickPlayerIds = new();
    private readonly List<(uint Id, long Number)> _keys = new();
    private readonly List<(uint Id, long Number)> _refusedKeys = new();
    private readonly List<uint> _checkIds = new();
    private readonly Dictionary<uint, long> _dbNumbers = new();
    private readonly List<Op> _valid = new();
    private readonly List<Op> _refused = new();
    private bool _commitStarted; // the commit of the attempt began: it may have landed even if it threw
    private bool _maybeLanded; // an attempt of this batch began its commit and failed: whether it wrote is unknown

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
    public event Action<uint, long>? PlayerDeadLettered;

    /// <summary>
    /// A change of this session (player, number) was refused because the database is at a later session of the
    /// player: this one writes nothing more and must leave the world. Raised on the consumer thread.
    /// </summary>
    public event Action<uint, long>? SessionSuperseded;

    /// <summary>Changes enqueued and not yet committed</summary>
    public long Pending => Interlocked.Read(ref _pending);

    /// <summary>Changes committed since start, in enqueue order (dead letters count as done)</summary>
    internal long Committed => Interlocked.Read(ref _committed);

    /// <summary>Writes that gave up (dead letters and stale sessions) since the start; read by the management API</summary>
    public long Refused => Interlocked.Read(ref _deadLettered) + Interlocked.Read(ref _staleRefused);

    internal long DeadLettered => Interlocked.Read(ref _deadLettered);

    /// <summary>Units refused because they came from a session older than the database's (not dead letters)</summary>
    internal long StaleRefused => Interlocked.Read(ref _staleRefused);

    /// <summary>First wait between two attempts of a batch; doubles each time, up to 30 s</summary>
    internal TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

#pragma warning disable VSTHRD003 // the loop was started by this instance
    internal Task Loop => _loop;

    /// <summary>
    /// Until the returned scope is disposed, the changes of this flow (also across awaits) are held and then
    /// queued as one unit, which a batch never splits: both or neither reach the database. Nested calls join
    /// the outer unit. A unit carries a write of every character it changes: the number checked is the writer's.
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
    public void SaveItem(ItemInstance item, PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id == Guid.Empty)
        {
            item.Id = Guid.NewGuid();
        }

        var writer = WriterOf(item.PlayerId, session);
        if (_deadPlayers.ContainsKey(KeyOf(writer, item.PlayerId)))
        {
            return; // see SavePlayer
        }

        Enqueue(new Op(ItemSave(item), null, null, null, null, writer));
    }

    /// <summary>Deletes the item row; <paramref name="playerId"/> is the owner (whose dead letter discards it)</summary>
    public void DeleteItem(Guid id, uint playerId, PlayerSession? session = null)
    {
        Enqueue(new Op(ItemDelete(id, playerId), null, null, null, null, WriterOf(playerId, session)));
    }

    /// <summary>
    /// Like <see cref="SaveItem"/>, but completes when the row is committed and throws if it was dead-lettered.
    /// For changes others can see right away (an item on the ground). Inside <see cref="BeginUnit"/> it only
    /// joins the unit.
    /// </summary>
    public Task SaveItemCommittedAsync(ItemInstance item, PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id == Guid.Empty)
        {
            item.Id = Guid.NewGuid();
        }

        return EnqueueCommittedAsync(new Op(ItemSave(item), null, null, null, null, WriterOf(item.PlayerId, session)));
    }

    /// <summary>Like <see cref="DeleteItem"/>, but as <see cref="SaveItemCommittedAsync"/></summary>
    public Task DeleteItemCommittedAsync(Guid id, uint playerId, PlayerSession? session = null) =>
        EnqueueCommittedAsync(new Op(ItemDelete(id, playerId), null, null, null, null, WriterOf(playerId, session)));

    /// <summary>
    /// Like <see cref="SavePlayer"/>, but completes when the row is committed and throws if it was dead-lettered
    /// or discarded (the player was dead-lettered before). For gold others can see right away (on the ground).
    /// </summary>
    public Task SavePlayerCommittedAsync(PlayerData player, PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        return EnqueueCommittedAsync(new Op(default, player.Clone(), null, null, null, WriterOf(player.Id, session),
            MoveScope.Current));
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
            [.. item.Sockets], [.. item.Attributes], MoveScope.Current);
    }

    private static ItemOp ItemDelete(Guid id, uint playerId) =>
        new(true, id, playerId, 0, default, 0, 0, [], [], MoveScope.Current);

    private async Task EnqueueCommittedAsync(Op op, bool alone = false)
    {
        // alone: its own unit, whatever unit the flow of the caller has open
        if (!alone && _unit.Value is { } unit)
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
    public void SavePlayer(PlayerData player, PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(player);
        var writer = WriterOf(player.Id, session);
        if (_deadPlayers.ContainsKey(KeyOf(writer, player.Id)))
        {
            // Dead-lettered: what is in memory includes a change the database refused; the next login reads
            // the database again (ForgetDeadLetter), so nothing of this session is written any more.
            return;
        }

        Enqueue(new Op(default, player.Clone(), null, null, null, writer, MoveScope.Current));
    }

    /// <summary>
    /// Replaces the player's saved affects with <paramref name="affects"/> (all of them, as they are now; the array
    /// is kept, so pass a new one). No I/O: safe in the tick. Discarded once the player is dead-lettered, as
    /// <see cref="SavePlayer"/>.
    /// </summary>
    public void SaveAffects(uint playerId, AffectData[] affects, PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(affects);
        var writer = WriterOf(playerId, session);
        if (_deadPlayers.ContainsKey(KeyOf(writer, playerId)))
        {
            return;
        }

        Enqueue(new Op(default, null, null, null, null, new AffectsOp(playerId, affects, writer)));
    }

    /// <summary>
    /// Inserts or updates the skill's row (by player and skill) with a copy of it as it is now. No I/O: safe in the
    /// tick. Discarded once the player is dead-lettered, as <see cref="SavePlayer"/>.
    /// </summary>
    public void SaveSkill(Skill skill, PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(skill);
        var writer = WriterOf(skill.PlayerId, session);
        if (_deadPlayers.ContainsKey(KeyOf(writer, skill.PlayerId)))
        {
            return;
        }

        Enqueue(new Op(default, null, null, null, null, new SkillOp(skill.Clone(), writer)));
    }

    /// <summary>
    /// Replaces the saved state of one quest of the player (QM-03) with a copy of <paramref name="state"/>: the state name
    /// and all its flags as they are now (what is not in it any more goes). Rows saved under <see cref="QuestStateData.Replaces"/>
    /// (older ids of the quest) go too. Coalesced per player and quest. No I/O: safe in the tick, and inside
    /// <see cref="BeginUnit"/> it joins the unit (the quest step, the items and the gold of a reward are written together).
    /// Discarded once the player is dead-lettered, as <see cref="SavePlayer"/>.
    /// </summary>
    public void SaveQuestState(uint playerId, QuestStateData state, PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        var writer = WriterOf(playerId, session);
        if (_deadPlayers.ContainsKey(KeyOf(writer, playerId)))
        {
            return;
        }

        Enqueue(new Op(default, null, null, null, null, new QuestOp(playerId, state, writer)));
    }

    /// <summary>
    /// Replaces the player's quick slots with a copy of <paramref name="slots"/> (a null one is empty) and completes
    /// when it is committed; throws if it was refused. Call it outside a <see cref="BeginUnit"/>, once the character
    /// is committed: inside one it joins the unit, and a bar the database refuses would take the character with it.
    /// </summary>
    public Task SaveQuickSlotsCommittedAsync(uint playerId, IReadOnlyList<QuickSlotData?> slots,
        PlayerSession? session = null)
    {
        ArgumentNullException.ThrowIfNull(slots);
        var rows = new List<QuickSlotRow>(slots.Count);
        for (var i = 0; i < slots.Count; i++)
        {
            if (slots[i] is { } slot) rows.Add(new QuickSlotRow((byte)i, slot.Type, slot.Position));
        }

        return EnqueueCommittedAsync(new Op(default, null, null, null, null,
            new QuickSlotsOp(playerId, [.. rows], WriterOf(playerId, session))));
    }

    /// <summary>
    /// A session of the player loaded it from the database: its changes are written again, and the dead letters
    /// of its older sessions are forgotten (call it after <see cref="FlushAsync"/>, which discarded what they had queued)
    /// </summary>
    public void ForgetDeadLetter(uint playerId, long session = 0)
    {
        foreach (var key in _deadPlayers.Keys)
        {
            if (key.Item1 == playerId && key.Item2 <= session) _deadPlayers.TryRemove(key, out _);
        }
    }

    /// <summary>The latest session of each player of this core: who writes a change that has no session of its own</summary>
    internal void Register(PlayerSession session) =>
        _current.AddOrUpdate(session.PlayerId, session, (_, old) => old.Number > session.Number ? old : session);

    internal void Unregister(PlayerSession session) =>
        _current.TryRemove(new KeyValuePair<uint, PlayerSession>(session.PlayerId, session));

    /// <summary>Whether a session of the character is alive in this core (from its selection until its scope is disposed)</summary>
    internal bool IsInPlay(uint playerId) => _current.ContainsKey(playerId);

    /// <summary>
    /// The session is the latest of its character in this core and nothing of it was refused (dead letter, a later
    /// selection): a trade checks both sides with this before it changes anything. A session with no character
    /// (id 0, an entity of a test) has nothing to check.
    /// </summary>
    public bool IsCurrent(PlayerSession? session) =>
        session is not { IsBound: true } s ||
        _current.TryGetValue(s.PlayerId, out var current) && ReferenceEquals(current, s) &&
        !_deadPlayers.ContainsKey((s.PlayerId, s.Number));

    /// <summary>Takes new changes: false once the queue is stopping (shutdown) or its loop ended</summary>
    public bool Accepting => !_stopping && !_loop.IsCompleted;

    /// <summary>
    /// A trade between two characters as one unit (never split by a batch): the moved items, each with the session
    /// of its new owner, and the row of both characters, also of one that only gives. Unlike the single-change
    /// methods it does not skip a dead-lettered character: the consumer then refuses the whole unit and ends the
    /// session of the other character too (their memory has what the unit changed), so one side is never written
    /// without the other. Completes when it is committed; throws if it was refused. No I/O: safe in the tick.
    /// </summary>
    public Task QueueTradeAsync(IReadOnlyList<(ItemInstance Item, PlayerSession? Session)> items, PlayerData first,
        PlayerSession? firstSession, PlayerData second, PlayerSession? secondSession)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        var ops = new List<Op>(items.Count + 2);
        foreach (var (item, session) in items)
        {
            if (item.Id == Guid.Empty) item.Id = Guid.NewGuid();
            ops.Add(new Op(ItemSave(item), null, null, null, null, WriterOf(item.PlayerId, session)));
        }

        ops.Add(new Op(default, first.Clone(), null, null, null, WriterOf(first.Id, firstSession), MoveScope.Current));
        ops.Add(new Op(default, second.Clone(), null, null, null, WriterOf(second.Id, secondSession), MoveScope.Current));
        return EnqueueCommittedAsync(new Op(default, null, null, ops.ToArray(), null), alone: true);
    }

    /// <summary>
    /// The session that writes: the one given, else the player's latest in this core (a GM command that gives an item
    /// to a player online here), else none, which is session 0: it only passes for a character never selected.
    /// </summary>
    private PlayerSession? WriterOf(uint playerId, PlayerSession? session) =>
        session is { PlayerId: not 0 } ? session
        : playerId != 0 && _current.TryGetValue(playerId, out var current) ? current
        : null;

    private static (uint Id, long Number) KeyOf(PlayerSession? session, uint playerId) =>
        session is null ? (playerId, 0) : (session.PlayerId, session.Number);

    /// <summary>
    /// Forgets the unit of the flow that calls: for work that outlives it (a logout started inside a unit would
    /// otherwise join a unit that is closed by then, and be lost)
    /// </summary>
    public void DetachUnit() => _unit.Value = null;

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

    private async Task RunAsync(CancellationToken token)
    {
        var reader = _channel.Reader;
        try
        {
            while (await reader.WaitToReadAsync(token))
            {
                _maybeLanded = false;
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

                _batch.Clear();
                _flushes.Clear();
            }

            await DrainAggregatesAsync(); // stopping: the channel is complete and empty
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
        for (var attempt = 1;; attempt++)
        {
            try
            {
                await WriteBatchAsync(_batch, token);
                FinishRefused();
                return;
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                _maybeLanded |= _commitStarted;
                _logger.LogError(e, "Write-behind batch of {Items} items and {Players} players failed (attempt {Attempt})",
                    _changes.Items.Count, _changes.Players.Count, attempt);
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

            _single[0] = unit;
            for (var attempt = 1;; attempt++)
            {
                try
                {
                    await WriteBatchAsync(_single, token);
                    FinishRefused();
                    unit.Done?.TrySetResult(); // committed: a kill before the rest of the batch must not fail it
                    break;
                }
                catch (Exception e) when (!token.IsCancellationRequested)
                {
                    _maybeLanded |= _commitStarted;
                    if (e is not DbUpdateException && attempt <= AloneDelays.Length)
                    {
                        await Task.Delay(RetryBaseDelay * AloneDelays[attempt - 1], token);
                        continue;
                    }

                    if (e is DbUpdateException || await DatabaseAnswersAsync(token))
                    {
                        DeadLetter(e);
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

        return _deadPlayers.ContainsKey(KeyOf(op));
    }

    /// <summary>The character and session number that wrote this change (not a unit)</summary>
    private static (uint Id, long Number) KeyOf(in Op op) => op.Row switch
    {
        PlayerSession session => KeyOf(session, 0),
        AffectsOp affects => KeyOf(affects.Session, affects.PlayerId),
        SkillOp skill => KeyOf(skill.Session, skill.Skill.PlayerId),
        QuickSlotsOp quickSlots => KeyOf(quickSlots.Session, quickSlots.PlayerId),
        QuestOp quest => KeyOf(quest.Session, quest.PlayerId),
        _ => KeyOf(null, op.Player?.Id ?? op.Item.PlayerId),
    };

    private static void CollectKeys(in Op op, List<(uint Id, long Number)> keys)
    {
        if (op.Unit is not null)
        {
            foreach (var inner in op.Unit) CollectKeys(inner, keys);
            return;
        }

        var key = KeyOf(op);
        if (key.Id != 0 && !keys.Contains(key)) keys.Add(key);
    }

    /// <summary>
    /// Drops a change queued by a player before its dead letter: memory has the refused change in it, so writing
    /// later changes would apply them on top of a database without it (the item stays and the gold comes too).
    /// The other players of a unit (a trade) are dead-lettered with it.
    /// </summary>
    private async Task DiscardAsync(Op op)
    {
        _changes.Clear();
        _changes.Add(op);
        _logger.LogError("Write-behind: discarded {Changes} queued changes of a dead-lettered player", Count(op));

        // Like a written batch: a unit is cached before it is committed (ItemExtensions.SetAsync), so its entries
        // can be ahead of the database. Gone before the disconnect, the next login reads the database.
        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            if (scope.ServiceProvider.GetService<ICacheManager>()?.Server is { } cache)
            {
                await EvictAsync(cache, _changes.Items.Keys, _changes.Players.Values);
            }
        }

        Report();
        // After a lost commit of this batch the earlier change may be in the database: not known, so not "refused"
        op.Done?.TrySetException(_maybeLanded
            ? new WriteOutcomeUnknownException(
                "Discarded after a commit that may have landed: not known whether this change was written")
            : new DeadLetterException(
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
    private void DeadLetter(Exception error)
    {
        var (items, players, affects, skills, quickSlots) = _changes;
        Interlocked.Increment(ref _deadLettered);
        DeadLetterCounter.Add(1);
        _logger.LogError(error, "Write-behind dead letter, not written: {Changes}",
            string.Join("; ", items.Values.Select(x => x.ToString())
                .Concat(players.Values.Select(x =>
                    $"player {x.Id} gold {x.Gold} level {x.Level} exp {x.Experience} at {x.PositionX},{x.PositionY}"))
                .Concat(affects.Select(x => $"player {x.Key} affects {string.Join(",", x.Value.Select(a => a.Type))}"))
                .Concat(skills.Values.Select(x => $"player {x.PlayerId} skill {x.SkillId} level {x.Level}"))
                .Concat(quickSlots.Select(x => $"player {x.Key} quick slots {x.Value.Rows.Length}"))
                .Concat(_changes.Quests.Values.Select(x =>
                    $"player {x.PlayerId} quest {x.Data.QuestId} state {x.Data.State} flags {x.Data.Flags.Count}"))));
        Report();
    }

    /// <summary>Marks the players of these changes dead-lettered and has them disconnected (once each)</summary>
    private void Report()
    {
        foreach (var (pid, session) in _changes.Sessions.ToArray())
        {
            if (pid == 0 || !_deadPlayers.TryAdd((pid, session), 0))
            {
                continue;
            }

            RaiseSafely(PlayerDeadLettered, pid, session);
        }
    }

    private void RaiseSafely(Action<uint, long>? handlers, uint playerId, long session)
    {
        try
        {
            handlers?.Invoke(playerId, session);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Write-behind: disconnecting player {PlayerId} failed", playerId);
        }
    }

    /// <summary>
    /// The only session check, at the start of the transaction: the rows of the batch's characters are locked by an
    /// update that changes nothing (a core that selects the character waits for this commit, and one that
    /// selected it before is seen), then their session numbers are read. A unit with a change of an older session is
    /// refused whole and taken out of <see cref="_changes"/>, before anything is coalesced; the rest goes on.
    /// </summary>
    private async Task<bool> RefuseStaleAsync(GameDbContext db, IReadOnlyList<Op> ops, CancellationToken token)
    {
        _checkIds.Clear();
        foreach (var (id, _) in _changes.Sessions)
        {
            if (id != 0) _checkIds.Add(id);
        }

        if (_checkIds.Count == 0) return false;

        _checkIds.Sort(); // the same lock order in every core
        var last = 0;
        for (var i = 1; i < _checkIds.Count; i++)
        {
            if (_checkIds[i] != _checkIds[last]) _checkIds[++last] = _checkIds[i];
        }

        _checkIds.RemoveRange(last + 1, _checkIds.Count - last - 1);
        await db.Players.Where(x => _checkIds.Contains(x.Id))
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.SessionNumber, p => p.SessionNumber), token);
        _dbNumbers.Clear();
        foreach (var row in await db.Players.AsNoTracking().Where(x => _checkIds.Contains(x.Id))
                     .Select(x => new { x.Id, x.SessionNumber }).ToListAsync(token))
        {
            _dbNumbers[row.Id] = row.SessionNumber;
        }

        _valid.Clear();
        _refusedKeys.Clear();
        foreach (var op in ops)
        {
            // A later change of a character of a refused unit is refused too: its memory already has what the
            // unit changed, so writing it would put a state that was never reached in the database.
            if (IsStale(op) || HasKeyIn(op, _refusedKeys))
            {
                _refused.Add(op);
                CollectKeys(op, _refusedKeys);
            }
            else
            {
                _valid.Add(op);
            }
        }

        if (_refused.Count == 0) return false;

        _changes.Clear();
        foreach (var op in _valid) _changes.Add(op);
        return true;
    }

    private static bool HasKeyIn(in Op op, List<(uint Id, long Number)> keys)
    {
        if (keys.Count == 0) return false;
        if (op.Unit is not null)
        {
            foreach (var inner in op.Unit)
            {
                if (HasKeyIn(inner, keys)) return true;
            }

            return false;
        }

        return keys.Contains(KeyOf(op));
    }

    /// <summary>
    /// A character that has no row (deleted) has no session: what a core still holds of it is stale, and refused like
    /// the writes of an older session (otherwise its items would fail on the foreign key until the dead letter)
    /// </summary>
    private bool IsStale(in Op op)
    {
        if (op.Unit is not null)
        {
            foreach (var inner in op.Unit)
            {
                if (IsStale(inner)) return true;
            }

            return false;
        }

        var (id, number) = KeyOf(op);
        return id != 0 && (!_dbNumbers.TryGetValue(id, out var current) || current != number);
    }

    /// <summary>
    /// Ends the units <see cref="RefuseStaleAsync"/> refused: a warning with the player and both numbers, the
    /// counter, the session that is behind told to leave (the others of the unit as dead letters: memory has a
    /// change that is not written), and the callers that wait told. If an earlier attempt of the batch may have
    /// committed, it is not known whether the change was written: <see cref="WriteOutcomeUnknownException"/>.
    /// </summary>
    private void FinishRefused()
    {
        foreach (var op in _refused)
        {
            Interlocked.Increment(ref _staleRefused);
            StaleSessionCounter.Add(1);
            _keys.Clear();
            CollectKeys(op, _keys);
            foreach (var (id, number) in _keys)
            {
                var stale = id != 0 && (!_dbNumbers.TryGetValue(id, out var current) || current != number);
                if (stale)
                {
                    _dbNumbers.TryGetValue(id, out current); // 0 for a character that has no row
                    _logger.LogWarning(
                        "Write-behind refused a write of player {PlayerId}: session {Session}, the database is at session {Current}",
                        id, number, current);
                }

                if (_deadPlayers.TryAdd((id, number), 0))
                {
                    RaiseSafely(stale ? SessionSuperseded : PlayerDeadLettered, id, number);
                }
            }

            op.Done?.TrySetException(_maybeLanded
                ? new WriteOutcomeUnknownException(
                    "The connection was lost while committing and the player's session changed: not known whether this was written")
                : new DeadLetterException("Refused: a later session of this player selected the character"));
        }

        _refused.Clear();
    }

    private async Task WriteBatchAsync(IReadOnlyList<Op> ops, CancellationToken token)
    {
        _commitStarted = false;
        _refused.Clear();
        _changes.Clear();
        foreach (var op in ops)
        {
            _changes.Add(op);
        }

        var (items, players, affects, skills, quickSlots) = _changes;
        if (_changes.IsEmpty)
        {
            return;
        }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var cache = scope.ServiceProvider.GetService<ICacheManager>()?.Server;

        // Before the transaction, so a crash between the commit and the cache update leaves a miss (read from
        // the database), never a cached value older or newer than the database. Also what is refused below.
        if (cache is not null)
        {
            await EvictAsync(cache, items.Keys, players.Values);
        }

        await using (var tx = await db.Database.BeginTransactionAsync(token))
        {
            if (await RefuseStaleAsync(db, ops, token) && _changes.IsEmpty)
            {
                return; // all refused: nothing to write, the transaction ends with its lock
            }

            _deleteIds.Clear();
            _saveIds.Clear();
            foreach (var (id, op) in items)
            {
                (op.Delete ? _deleteIds : _saveIds).Add(id);
            }

            _playerIds.Clear();
            _playerIds.AddRange(players.Keys);

            var movedAt = DateTime.UtcNow;
            await LoadPriorItemsAsync(db, token);
            if (LogMovements) LogItemMovements(db, movedAt);

            if (_deleteIds.Count > 0)
            {
                await db.Items.Where(x => _deleteIds.Contains(x.Id)).ExecuteDeleteAsync(token);
            }

            if (_saveIds.Count > 0)
            {
                var existing = _priorItems; // read before the deletes: the saved ids are not among them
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
                    if (existing.ContainsKey(id))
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
                _priorGold.Clear();
                foreach (var entity in entities) _priorGold[entity.Id] = entity.Gold;
                foreach (var entity in entities)
                {
                    DbPlayerRepository.CopyTo(players[entity.Id], entity);
                }
                if (LogMovements) LogYangMovements(db, movedAt);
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

            if (quickSlots.Count > 0)
            {
                _quickPlayerIds.Clear();
                _quickPlayerIds.AddRange(quickSlots.Keys);
                await db.PlayerQuickSlots.Where(x => _quickPlayerIds.Contains(x.PlayerId)).ExecuteDeleteAsync(token);
                foreach (var (playerId, op) in quickSlots)
                {
                    foreach (var row in op.Rows)
                    {
#pragma warning disable VSTHRD103 // use async overload - no because efcore
                        db.PlayerQuickSlots.Add(new PlayerQuickSlot
                        {
                            PlayerId = playerId, Slot = row.Slot, Type = row.Type, Value = row.Value,
                        });
#pragma warning restore VSTHRD103
                    }
                }
            }

            if (skills.Count > 0)
            {
                // upsert by player and skill
                var skillPlayers = skills.Keys.Select(x => x.Item1).Distinct().ToList();
                // no unique index on (player, skill): a repeated row keeps the first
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
                        (row.Level, row.MasterType, row.NextReadTime, row.ReadsRequired, row.GrandMasterReads, row.UpdatedAt) =
                            ((byte)skill.Level, skill.MasterType, skill.NextReadTime, skill.ReadsRequired,
                                skill.GrandMasterReads, now);
                        continue;
                    }

#pragma warning disable VSTHRD103 // use async overload - no because efcore
                    db.PlayerSkills.Add(new PlayerSkill
                    {
                        Id = Guid.NewGuid(), PlayerId = skill.PlayerId, SkillId = (uint)skill.SkillId,
                        MasterType = skill.MasterType, Level = (byte)skill.Level, NextReadTime = skill.NextReadTime,
                        ReadsRequired = skill.ReadsRequired, GrandMasterReads = skill.GrandMasterReads,
                        CreatedAt = now, UpdatedAt = now,
                    });
#pragma warning restore VSTHRD103
                }
            }

            if (_changes.Quests.Count > 0)
            {
                await WriteQuestsAsync(db, _changes.Quests, token);
            }

            if (LogMovements) EmitAggregates(db, movedAt);

            // A new context per batch: a failed batch leaves no Added entity behind for the next one
            await db.SaveChangesAsync(token);
            _commitStarted = true;
            await tx.CommitAsync(CancellationToken.None); // once committing, commit: the counters follow it
            CommitAggregates();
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

    /// <summary>
    /// Writes the quest states of a batch: one read of the players' rows, then the difference (new rows, changed
    /// state and flags, flags that are gone, rows of a quest with nothing left, and the rows of older ids that a quest
    /// replaces). EF sends the changes in a few statements, however many quests the batch has.
    /// </summary>
    private static async Task WriteQuestsAsync(GameDbContext db, Dictionary<(uint, string), QuestOp> quests,
        CancellationToken token)
    {
        var players = quests.Keys.Select(x => x.Item1).Distinct().ToList();
        var rows = (await db.PlayerQuests.Include(x => x.Flags).Where(x => players.Contains(x.PlayerId))
            .ToListAsync(token)).ToDictionary(x => (x.PlayerId, x.QuestId));
        foreach (var ((playerId, questId), op) in quests)
        {
            var data = op.Data;
            foreach (var old in data.Replaces ?? [])
            {
                if (rows.Remove((playerId, old), out var oldRow)) db.PlayerQuests.Remove(oldRow);
            }

            rows.TryGetValue((playerId, questId), out var row);
            if (data.State.Length == 0 && data.Flags.Count == 0)
            {
                if (row is not null) db.PlayerQuests.Remove(row);
                continue;
            }

            if (row is null)
            {
                row = new PlayerQuest { PlayerId = playerId, QuestId = questId };
#pragma warning disable VSTHRD103 // use async overload - no because efcore
                db.PlayerQuests.Add(row);
#pragma warning restore VSTHRD103
            }

            row.State = data.State;
            foreach (var gone in row.Flags.Where(x => !data.Flags.Any(f => f.Key == x.Name)).ToList())
            {
                row.Flags.Remove(gone);
                db.PlayerQuestFlags.Remove(gone);
            }

            foreach (var (name, value) in data.Flags)
            {
                var flag = row.Flags.FirstOrDefault(x => x.Name == name);
                if (flag is null)
                {
                    row.Flags.Add(new PlayerQuestFlag { PlayerId = playerId, QuestId = questId, Name = name, Value = value });
                }
                else
                {
                    flag.Value = value;
                }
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
        _stopping = true;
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

        _stopping = true;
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
        ItemAttribute[] Attributes,
        MoveTag? Tag = null);

    /// <summary>All the affects of a player, replacing the saved ones</summary>
    private sealed record AffectsOp(uint PlayerId, AffectData[] Rows, PlayerSession? Session);

    private sealed record SkillOp(Skill Skill, PlayerSession? Session);

    /// <summary>The whole state of one quest of a player, replacing the saved one</summary>
    private sealed record QuestOp(uint PlayerId, QuestStateData Data, PlayerSession? Session);

    private readonly record struct QuickSlotRow(byte Slot, byte Type, byte Value);

    /// <summary>The whole quick bar of a player, replacing the saved one</summary>
    private sealed record QuickSlotsOp(uint PlayerId, QuickSlotRow[] Rows, PlayerSession? Session);

    /// <summary>What a batch writes: its ops joined, the last change of each item, player, skill... winning</summary>
    private sealed class Changes
    {
        public readonly Dictionary<Guid, ItemOp> Items = new();
        public readonly List<ItemOp> ItemSeq = new(); // every item change, in order: the movement log needs each step
        public readonly List<(PlayerData Data, MoveTag? Tag)> PlayerSeq = new();
        public readonly Dictionary<uint, PlayerData> Players = new();
        public readonly Dictionary<uint, AffectData[]> Affects = new();
        public readonly Dictionary<(uint, ESkill), Skill> Skills = new();
        public readonly Dictionary<uint, QuickSlotsOp> QuickSlots = new();
        public readonly Dictionary<(uint, string), QuestOp> Quests = new();
        public readonly HashSet<(uint, long)> Sessions = new(); // who wrote the changes

        public bool IsEmpty => Items.Count == 0 && Players.Count == 0 && Affects.Count == 0 && Skills.Count == 0 &&
                               QuickSlots.Count == 0 && Quests.Count == 0;

        public void Deconstruct(out Dictionary<Guid, ItemOp> items, out Dictionary<uint, PlayerData> players,
            out Dictionary<uint, AffectData[]> affects, out Dictionary<(uint, ESkill), Skill> skills,
            out Dictionary<uint, QuickSlotsOp> quickSlots) =>
            (items, players, affects, skills, quickSlots) = (Items, Players, Affects, Skills, QuickSlots);

        public void Clear()
        {
            Items.Clear();
            ItemSeq.Clear();
            PlayerSeq.Clear();
            Players.Clear();
            Affects.Clear();
            Skills.Clear();
            QuickSlots.Clear();
            Quests.Clear();
            Sessions.Clear();
        }

        public void Add(in Op op)
        {
            if (op.Unit is not null)
            {
                foreach (var inner in op.Unit)
                {
                    Add(inner);
                }
            }
            else if (op.Row is AffectsOp affects)
            {
                Sessions.Add(KeyOf(affects.Session, affects.PlayerId));
                Affects[affects.PlayerId] = affects.Rows;
            }
            else if (op.Row is SkillOp { Skill: var skill } skillOp)
            {
                Sessions.Add(KeyOf(skillOp.Session, skill.PlayerId));
                Skills[(skill.PlayerId, skill.SkillId)] = skill;
            }
            else if (op.Row is QuestOp quest)
            {
                Sessions.Add(KeyOf(quest.Session, quest.PlayerId));
                Quests[(quest.PlayerId, quest.Data.QuestId)] = quest;
            }
            else if (op.Row is QuickSlotsOp quickSlots)
            {
                Sessions.Add(KeyOf(quickSlots.Session, quickSlots.PlayerId));
                QuickSlots[quickSlots.PlayerId] = quickSlots;
            }
            else if (op.Player is not null)
            {
                Sessions.Add(KeyOf(op.Row as PlayerSession, op.Player.Id));
                Players[op.Player.Id] = op.Player;
                PlayerSeq.Add((op.Player, op.Tag));
            }
            else
            {
                Sessions.Add(KeyOf(op.Row as PlayerSession, op.Item.PlayerId));
                Items[op.Item.Id] = op.Item;
                ItemSeq.Add(op.Item);
            }
        }
    }

    /// <summary>
    /// One change, a flush marker, or a unit of changes; <c>Done</c> completes when it is committed. <c>Row</c> is
    /// an <see cref="AffectsOp"/>, a <see cref="SkillOp"/>, a <see cref="QuestOp"/> or a <see cref="QuickSlotsOp"/>, and for an item or a player
    /// the <see cref="PlayerSession"/> that wrote it (null: session 0): one field for them keeps the op, which every
    /// change of the tick copies into the queue, as small as it was
    /// </summary>
    private readonly record struct Op(
        ItemOp Item,
        PlayerData? Player,
        TaskCompletionSource? Flush,
        Op[]? Unit,
        TaskCompletionSource? Done,
        object? Row = null,
        MoveTag? Tag = null);
}
