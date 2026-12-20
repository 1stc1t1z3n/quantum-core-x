using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Persistence;

/// <summary>
/// Write-behind for players and items (ADR-003). Callers enqueue immutable snapshots and go on; one consumer
/// coalesces what is queued (last write per item <see cref="Guid"/> and per player wins), writes each batch in
/// one transaction and only then updates the cache. FIFO with a single consumer, so batches commit in the order
/// the changes were made: a crash keeps a prefix of the changes, never a later change without an earlier one.
/// Stopping the host drains the queue (<see cref="StopAsync"/>); disposing without stopping does not.
/// </summary>
public sealed class WriteBehindQueue : IHostedService, IDisposable
{
    internal const int MAX_BATCH = 256;
    private const int PENDING_WARNING = 10_000;

    private readonly Channel<Op> _channel = Channel.CreateUnbounded<Op>(new UnboundedChannelOptions { SingleReader = true });

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WriteBehindQueue> _logger;
    private readonly CancellationTokenSource _kill = new();
    private readonly Task _loop;
    private long _pending;
    private long _committed;
    private int _disposed;

    // Reused by the single consumer
    private readonly Dictionary<Guid, ItemOp> _items = new();
    private readonly Dictionary<uint, PlayerData> _players = new();
    private readonly List<TaskCompletionSource> _flushes = new();
    private readonly List<Guid> _deleteIds = new();
    private readonly List<Guid> _saveIds = new();
    private readonly List<uint> _playerIds = new();

    public WriteBehindQueue(IServiceScopeFactory scopeFactory, ILogger<WriteBehindQueue> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        // Runs from construction, not from StartAsync: code without a host (tools, tests) still gets its writes
        _loop = Task.Run(() => RunAsync(_kill.Token));
    }

    /// <summary>Changes enqueued and not yet committed</summary>
    public long Pending => Interlocked.Read(ref _pending);

    /// <summary>Changes committed since start, in enqueue order</summary>
    internal long Committed => Interlocked.Read(ref _committed);

#pragma warning disable VSTHRD003 // the loop was started by this instance
    internal Task Loop => _loop;

    /// <summary>Inserts or updates the item row (by <see cref="ItemInstance.Id"/>, given one if empty)</summary>
    public void SaveItem(ItemInstance item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.Id == Guid.Empty)
        {
            item.Id = Guid.NewGuid();
        }

        Enqueue(new Op(new ItemOp(false, item.Id, item.PlayerId, item.ItemId, item.Window, item.Position,
            item.Count), null, null));
    }

    public void DeleteItem(Guid id)
    {
        Enqueue(new Op(new ItemOp(true, id, 0, 0, default, 0, 0), null, null));
    }

    /// <summary>Updates the player row with a copy of <paramref name="player"/> as it is now</summary>
    public void SavePlayer(PlayerData player)
    {
        ArgumentNullException.ThrowIfNull(player);
        Enqueue(new Op(default, player.Clone(), null));
    }

    /// <summary>Completes when everything enqueued before the call is committed (or the queue was killed)</summary>
    public Task FlushAsync()
    {
        if (Pending == 0 || _loop.IsCompleted)
        {
            return Task.CompletedTask;
        }

        var flush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_channel.Writer.TryWrite(new Op(default, null, flush)))
        {
            return Task.CompletedTask; // stopped: nothing more will be committed
        }

        return Task.WhenAny(flush.Task, _loop);
    }
#pragma warning restore VSTHRD003

    private void Enqueue(in Op op)
    {
        var pending = Interlocked.Increment(ref _pending);
        if (!_channel.Writer.TryWrite(op))
        {
            Interlocked.Decrement(ref _pending);
            _logger.LogCritical("Write-behind already stopped: a change of {Kind} was not saved",
                op.Player is null ? "an item" : "a player");
            return;
        }

        if (pending % PENDING_WARNING == 0)
        {
            _logger.LogWarning("Write-behind is {Pending} changes behind the database", pending);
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

                    if (op.Player is not null)
                    {
                        _players[op.Player.Id] = op.Player;
                    }
                    else
                    {
                        _items[op.Item.Id] = op.Item;
                    }

                    count++;
                }

                await WriteWithRetryAsync(token);
                // No await between the commit and these: a batch is either committed and counted or neither
                Interlocked.Add(ref _committed, count);
                Interlocked.Add(ref _pending, -count);
                foreach (var flush in _flushes)
                {
                    flush.TrySetResult();
                }

                _items.Clear();
                _players.Clear();
                _flushes.Clear();
            }
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            // killed: what was not committed is lost, the open transaction rolls back
        }
    }

    private async Task WriteWithRetryAsync(CancellationToken token)
    {
        if (_items.Count == 0 && _players.Count == 0)
        {
            return;
        }

        for (var attempt = 1;; attempt++)
        {
            try
            {
                await WriteBatchAsync(token);
                return;
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                // ponytail: retries the whole batch forever (never drops a change); a row that can never be
                // written (constraint) blocks the queue: split the batch per key if that ever happens
                var delay = TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(attempt, 5)));
                _logger.LogError(e,
                    "Write-behind batch of {Items} items and {Players} players failed (attempt {Attempt}), retrying in {Delay}",
                    _items.Count, _players.Count, attempt, delay);
                await Task.Delay(delay, token);
            }
        }
    }

    private async Task WriteBatchAsync(CancellationToken token)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        var cache = scope.ServiceProvider.GetService<ICacheManager>()?.Server;

        _deleteIds.Clear();
        _saveIds.Clear();
        foreach (var (id, op) in _items)
        {
            (op.Delete ? _deleteIds : _saveIds).Add(id);
        }

        _playerIds.Clear();
        _playerIds.AddRange(_players.Keys);

        // Before the transaction, so a crash between the commit and the cache update leaves a miss (read from
        // the database), never a cached value older or newer than the database
        if (cache is not null)
        {
            foreach (var id in _items.Keys)
            {
                await cache.DelAsync("item:" + id);
            }

            foreach (var player in _players.Values)
            {
                await cache.DelAsync(PlayerKey(player));
                await cache.DelAsync(AccountSlotKey(player));
            }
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
                    var op = _items[id];
                    var entity = new Item
                    {
                        Id = id,
                        PlayerId = op.PlayerId,
                        ItemId = op.ItemId,
                        Window = (byte)op.Window,
                        Position = op.Position,
                        Count = op.Count,
                        CreatedAt = now,
                        UpdatedAt = now,
                    };
                    if (existing.Contains(id))
                    {
                        var entry = db.Items.Attach(entity);
                        entry.State = EntityState.Modified;
                        entry.Property(x => x.CreatedAt).IsModified = false;
                        entry.Property(x => x.ItemId).IsModified = false;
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
                    DbPlayerRepository.CopyTo(_players[entity.Id], entity);
                }
            }

            await db.SaveChangesAsync(token);
            await tx.CommitAsync(CancellationToken.None); // once committing, commit: the counters follow it
        }

        if (cache is not null)
        {
            foreach (var id in _saveIds)
            {
                var op = _items[id];
                await cache.SetAsync("item:" + id, new ItemInstance
                {
                    Id = id, PlayerId = op.PlayerId, ItemId = op.ItemId, Window = op.Window,
                    Position = op.Position, Count = op.Count
                });
            }

            foreach (var player in _players.Values)
            {
                await cache.SetAsync(PlayerKey(player), player);
                await cache.SetAsync(AccountSlotKey(player), player);
            }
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
            await _kill.CancelAsync();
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

    private readonly record struct ItemOp(
        bool Delete,
        Guid Id,
        uint PlayerId,
        uint ItemId,
        WindowType Window,
        uint Position,
        byte Count);

    private readonly record struct Op(ItemOp Item, PlayerData? Player, TaskCompletionSource? Flush);
}
