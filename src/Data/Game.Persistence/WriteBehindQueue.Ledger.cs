using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using QuantumCore.API.Core.Models;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Persistence;

/// <summary>
/// The movement log (item and yang). The consumer works out each movement from what the database has and what the
/// batch changes it to, in the order the changes were made (a drop and a pickup in one batch are two lines), and adds
/// the lines to the same transaction: the change and its line are both there or neither. The reason comes from the
/// <see cref="MoveScope"/> the flow opened when it queued the change. The tick only copies a pointer to it.
/// Consumables (reason Used) and yang picked up are written as totals per player, reason and
/// <see cref="AggregateWindow"/> (they would be most of the log): those lines come up to a window after the change,
/// at the next batch after it, and a crash loses the total of at most that window.
/// </summary>
public sealed partial class WriteBehindQueue
{
    private static readonly Counter<long> UnspecifiedCounter = Meter.CreateCounter<long>("WriteBehindUnspecifiedMovements");

    /// <summary>Off only to measure what the log costs (docs/design/historico-de-itens.md): production always writes it</summary>
    internal bool LogMovements { get; set; } = true;

    /// <summary>How long totals gather before they are written (a minute; zero: at the batch that has them)</summary>
    internal TimeSpan AggregateWindow { get; set; } = TimeSpan.FromMinutes(1);

    private readonly record struct PriorItem(uint PlayerId, uint ItemId, int Count);

    private readonly record struct AggKey(bool Item, uint Player, short Reason, uint Vnum, bool Outgoing);

    private record struct AggValue(long Sum, int Events, long Balance, DateTime First, uint Vnum);

    private readonly Dictionary<Guid, PriorItem> _priorItems = new();
    private readonly Dictionary<uint, long> _priorGold = new();
    private readonly List<Guid> _priorIds = new();
    private readonly Dictionary<AggKey, AggValue> _agg = new(); // totals waiting for their window
    private readonly Dictionary<AggKey, AggValue> _aggKeep = new(); // what stays after this batch commits
    private readonly List<(AggKey Key, long Sum, long Balance)> _aggAdds = new();

    private async Task LoadPriorItemsAsync(GameDbContext db, CancellationToken token)
    {
        _priorItems.Clear();
        if (_changes.Items.Count == 0) return;
        _priorIds.Clear();
        _priorIds.AddRange(_changes.Items.Keys);
        await foreach (var row in db.Items.Where(x => _priorIds.Contains(x.Id))
                           .Select(x => new { x.Id, x.PlayerId, x.ItemId, x.Count }).AsAsyncEnumerable()
                           .WithCancellation(token))
        {
            _priorItems[row.Id] = new PriorItem(row.PlayerId, row.ItemId, row.Count);
        }
    }

    /// <summary>One line per step of every item of the batch whose owner, count or vnum changed (or that an upgrade changed)</summary>
    private long _unspecifiedWarnedAt;
    private int _unspecified;

    /// <summary>A change with no reason: counted every time, logged once a minute with how many came since (a flow that forgot its scope would otherwise flood the log)</summary>
    private void NoteUnspecified(string what)
    {
        UnspecifiedCounter.Add(1);
        _unspecified++;
        var now = Environment.TickCount64;
        if (_unspecifiedWarnedAt != 0 && now - _unspecifiedWarnedAt < 60_000) return;
        _unspecifiedWarnedAt = now;
        _logger.LogWarning("{Count} movements with no reason since the last warning (a flow did not open a MoveScope); the last one: {What}", _unspecified, what);
        _unspecified = 0;
    }

    private readonly List<ItemMovement> _itemLines = [];
    private readonly List<YangMovement> _yangLines = [];

    private void LogItemMovements(GameDbContext db, DateTime now)
    {
        _aggAdds.Clear();
        _itemLines.Clear();
        _yangLines.Clear();
        if (_changes.ItemSeq.Count == 0) return;
        var state = new Dictionary<Guid, PriorItem?>(); // the item as it is after each step
        foreach (var (id, prior) in _priorItems) state[id] = prior;
        foreach (var op in _changes.ItemSeq)
        {
            var before = state.TryGetValue(op.Id, out var b) ? b : null;
            PriorItem? after = op.Delete ? null : new PriorItem(op.PlayerId, op.ItemId, op.Count);
            state[op.Id] = after;
            var reason = op.Tag?.Reason ?? MoveReason.Unspecified;
            var vnum = (after ?? before)?.ItemId ?? 0;
            var wrote = false;

            void Line(uint? from, uint? to, int count, uint? previousVnum = null)
            {
                wrote = true;
                if (op.Tag is { Aggregated: true } && to is null && from is { } owner)
                {
                    _aggAdds.Add((new AggKey(true, owner, (short)reason, vnum, true), count, 0));
                    return;
                }

                _itemLines.Add(new ItemMovement
                {
                    At = now, Reason = (short)reason, OperationId = op.Tag?.OperationId ?? Guid.Empty, ItemId = op.Id,
                    Vnum = vnum, PreviousVnum = previousVnum, Count = count, FromPlayerId = from, ToPlayerId = to,
                    RelatedItemId = op.Tag is { RelatedItemId: var rel } && rel != Guid.Empty ? rel : null,
                });
            }

            // what left an owner, then what the new owner (or the same one) got: the lines of an item always add up
            // to what the database holds
            if (before is { } bf && after is { } af)
            {
                if (bf.PlayerId != af.PlayerId)
                {
                    Line(bf.PlayerId, af.PlayerId, bf.Count);
                    if (af.Count > bf.Count) Line(null, af.PlayerId, af.Count - bf.Count);
                    else if (af.Count < bf.Count) Line(af.PlayerId, null, bf.Count - af.Count);
                }
                else if (af.Count > bf.Count)
                {
                    Line(null, af.PlayerId, af.Count - bf.Count);
                }
                else if (af.Count < bf.Count)
                {
                    Line(af.PlayerId, null, bf.Count - af.Count);
                }
                else if (bf.ItemId != af.ItemId)
                {
                    Line(af.PlayerId, af.PlayerId, af.Count, bf.ItemId); // changed into another: stays with its owner
                }
                else if (reason == MoveReason.UpgradeSuccess)
                {
                    Line(af.PlayerId, af.PlayerId, af.Count); // improved (sockets, bonuses): stays with its owner
                }
            }
            else if (after is { } created)
            {
                Line(null, created.PlayerId, created.Count);
            }
            else if (before is { } gone)
            {
                Line(gone.PlayerId, null, gone.Count);
            }

            if (wrote && reason == MoveReason.Unspecified)
            {
                NoteUnspecified($"item {op.Id}");
            }
        }

        db.ItemMovements.AddRange(_itemLines); // in a block: one change-tracker pass, not one per line
        _itemLines.Clear();
    }

    /// <summary>One line per change of yang between the saved row and each step of the batch</summary>
    private void LogYangMovements(GameDbContext db, DateTime now)
    {
        foreach (var (data, tag) in _changes.PlayerSeq)
        {
            if (!_priorGold.TryGetValue(data.Id, out var previous) || previous == data.Gold) continue;
            _priorGold[data.Id] = data.Gold;
            var reason = tag?.Reason ?? MoveReason.Unspecified;
            if (reason == MoveReason.Unspecified)
            {
                NoteUnspecified($"yang of player {data.Id}");
            }

            if (tag is { Aggregated: true })
            {
                _aggAdds.Add((new AggKey(false, data.Id, (short)reason, 0, false), data.Gold - previous, data.Gold));
                continue;
            }

            _yangLines.Add(new YangMovement
            {
                At = now, Reason = (short)reason, OperationId = tag?.OperationId ?? Guid.Empty, PlayerId = data.Id,
                Delta = data.Gold - previous, BalanceAfter = data.Gold,
            });
        }

        db.YangMovements.AddRange(_yangLines);
        _yangLines.Clear();
    }

    /// <summary>
    /// Adds what the batch gathered to the waiting totals and writes the ones whose window is over (all of them when
    /// <paramref name="all"/>). What stays is only kept after the commit (<see cref="CommitAggregates"/>).
    /// </summary>
    private void EmitAggregates(GameDbContext db, DateTime now, bool all = false)
    {
        if (_agg.Count == 0 && _aggAdds.Count == 0) return;
        _aggKeep.Clear();
        foreach (var (key, value) in _agg) _aggKeep[key] = value;
        foreach (var (key, sum, balance) in _aggAdds)
        {
            _aggKeep[key] = _aggKeep.TryGetValue(key, out var v)
                ? v with { Sum = v.Sum + sum, Events = v.Events + 1, Balance = balance != 0 ? balance : v.Balance }
                : new AggValue(sum, 1, balance, now, key.Vnum);
        }

        List<AggKey>? emitted = null;
        foreach (var (key, value) in _aggKeep)
        {
            if (!all && now - value.First < AggregateWindow) continue;
            (emitted ??= []).Add(key);
            if (key.Item)
            {
                db.ItemMovements.Add(new ItemMovement
                {
                    At = value.First, Reason = key.Reason, ItemId = Guid.Empty, Vnum = key.Vnum, Count = (int)value.Sum,
                    Events = value.Events, FromPlayerId = key.Player,
                });
            }
            else
            {
                db.YangMovements.Add(new YangMovement
                {
                    At = value.First, Reason = key.Reason, PlayerId = key.Player, Delta = value.Sum,
                    BalanceAfter = value.Balance, Events = value.Events,
                });
            }
        }

        if (emitted is not null)
        {
            foreach (var key in emitted) _aggKeep.Remove(key);
        }
    }

    private void CommitAggregates()
    {
        if (_agg.Count == 0 && _aggAdds.Count == 0) return;
        _agg.Clear();
        foreach (var (key, value) in _aggKeep) _agg[key] = value;
        _aggAdds.Clear();
    }

    /// <summary>At shutdown: the totals that still wait are written (best effort, the changes they sum are already saved)</summary>
    private async Task DrainAggregatesAsync()
    {
        if (_agg.Count == 0) return;
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            _aggAdds.Clear();
            EmitAggregates(db, DateTime.UtcNow, all: true);
            await db.SaveChangesAsync(CancellationToken.None);
            CommitAggregates();
        }
        catch (Exception e)
        {
            _logger.LogError(e, "The movement totals of the last minute were not written");
        }
    }
}
