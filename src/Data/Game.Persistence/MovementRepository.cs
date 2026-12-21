using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Persistence;

/// <summary>Reads of the movement log (read only: nothing here changes a line). What the management API uses.</summary>
public interface IMovementRepository
{
    /// <summary>Where an item came from, who it passed through and where it ended: its lines, oldest first</summary>
    Task<IReadOnlyList<ItemMovement>> GetItemTrailAsync(Guid itemId, int limit = 500, CancellationToken token = default);

    /// <summary>The item lines that left or reached a player in a period, newest first</summary>
    Task<IReadOnlyList<ItemMovement>> GetPlayerItemMovementsAsync(uint playerId, DateTime from, DateTime to,
        int limit = 500, long? beforeId = null, CancellationToken token = default);

    /// <summary>Why the yang of a player changed in a period, newest first</summary>
    Task<IReadOnlyList<YangMovement>> GetYangMovementsAsync(uint playerId, DateTime from, DateTime to,
        int limit = 500, long? beforeId = null, CancellationToken token = default);

    /// <summary>All the lines of one operation (a trade, an upgrade, a purchase)</summary>
    Task<(IReadOnlyList<ItemMovement> Items, IReadOnlyList<YangMovement> Yang)> GetOperationAsync(Guid operationId,
        CancellationToken token = default);
}

public class MovementRepository(GameDbContext db) : IMovementRepository
{
    public async Task<IReadOnlyList<ItemMovement>> GetItemTrailAsync(Guid itemId, int limit = 500,
        CancellationToken token = default) =>
        await db.ItemMovements.AsNoTracking().Where(x => x.ItemId == itemId).OrderBy(x => x.Id).Take(limit)
            .ToListAsync(token);

    public async Task<IReadOnlyList<ItemMovement>> GetPlayerItemMovementsAsync(uint playerId, DateTime from,
        DateTime to, int limit = 500, long? beforeId = null, CancellationToken token = default) =>
        await db.ItemMovements.AsNoTracking()
            .Where(x => (x.FromPlayerId == playerId || x.ToPlayerId == playerId) && x.At >= from && x.At < to &&
                        (beforeId == null || x.Id < beforeId))
            .OrderByDescending(x => x.Id).Take(limit).ToListAsync(token);

    public async Task<IReadOnlyList<YangMovement>> GetYangMovementsAsync(uint playerId, DateTime from, DateTime to,
        int limit = 500, long? beforeId = null, CancellationToken token = default) =>
        await db.YangMovements.AsNoTracking()
            .Where(x => x.PlayerId == playerId && x.At >= from && x.At < to && (beforeId == null || x.Id < beforeId))
            .OrderByDescending(x => x.Id).Take(limit).ToListAsync(token);

    public async Task<(IReadOnlyList<ItemMovement> Items, IReadOnlyList<YangMovement> Yang)> GetOperationAsync(
        Guid operationId, CancellationToken token = default) =>
        (await db.ItemMovements.AsNoTracking().Where(x => x.OperationId == operationId).OrderBy(x => x.Id)
                .ToListAsync(token),
            await db.YangMovements.AsNoTracking().Where(x => x.OperationId == operationId).OrderBy(x => x.Id)
                .ToListAsync(token));
}

/// <summary>Configuration of the log, section <c>Movements</c></summary>
public class MovementOptions
{
    /// <summary>Lines older than this many days are deleted; 0 (the default) keeps everything and the task does nothing</summary>
    public int RetentionDays { get; set; }

    /// <summary>Lines deleted per statement: small, so the tables are never locked for long</summary>
    public int BatchSize { get; set; } = 2000;

    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);
}

/// <summary>Deletes the old lines of the log in batches; off unless <see cref="MovementOptions.RetentionDays"/> is set</summary>
public sealed class MovementRetentionService(IServiceScopeFactory scopes, IOptions<MovementOptions> options,
    TimeProvider time, ILogger<MovementRetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PurgeAsync(stoppingToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogError(e, "Purging the movement log failed; trying again at the next interval");
            }

            try
            {
                await Task.Delay(options.Value.Interval, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Deletes the lines older than the retention, a batch at a time; returns how many</summary>
    internal async Task<int> PurgeAsync(CancellationToken token)
    {
        var o = options.Value;
        if (o.RetentionDays <= 0) return 0;
        var limit = time.GetUtcNow().UtcDateTime.AddDays(-o.RetentionDays);
        var total = 0;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
        int deleted;
        do
        {
            // the oldest lines by id, no index on the date: the ones of them older than the limit (O(batch), never a scan)
            var head = await db.ItemMovements.OrderBy(x => x.Id).Select(x => new { x.Id, x.At })
                .Take(o.BatchSize).ToListAsync(token);
            var ids = head.TakeWhile(x => x.At < limit).Select(x => x.Id).ToList();
            deleted = ids.Count == 0 ? 0 : await db.ItemMovements.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(token);
            total += deleted;
        } while (deleted == o.BatchSize && !token.IsCancellationRequested);

        do
        {
            var head = await db.YangMovements.OrderBy(x => x.Id).Select(x => new { x.Id, x.At })
                .Take(o.BatchSize).ToListAsync(token);
            var ids = head.TakeWhile(x => x.At < limit).Select(x => x.Id).ToList();
            deleted = ids.Count == 0 ? 0 : await db.YangMovements.Where(x => ids.Contains(x.Id)).ExecuteDeleteAsync(token);
            total += deleted;
        } while (deleted == o.BatchSize && !token.IsCancellationRequested);

        if (total > 0) logger.LogInformation("Movement log: {Count} lines older than {Days} days deleted", total, o.RetentionDays);
        return total;
    }
}
