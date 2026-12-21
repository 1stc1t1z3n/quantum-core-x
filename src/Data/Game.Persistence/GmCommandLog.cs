using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Persistence;

/// <summary>What the log keeps of one command (S2-49)</summary>
public sealed record GmCommandRecord(DateTime OccurredAt, Guid AccountId, uint PlayerId, string PlayerName,
    string Command, string Arguments, string? Target, GmCommandResult Outcome, string? Detail);

/// <summary>
/// How long the log keeps its lines. 0, the default, keeps them all: a log that deletes itself is a decision for whoever
/// runs the server. With a value, a line older than that many days is removed once a day.
/// </summary>
public sealed class GmCommandLogOptions
{
    public const string CONFIG_SECTION = "GmCommandLog";
    [System.ComponentModel.DataAnnotations.Range(0, 36500)] public int RetentionDays { get; set; }
}

/// <summary>The record of the commands of players with permissions; <see cref="Record"/> never waits</summary>
public interface IGmCommandLog
{
    void Record(GmCommandRecord record);
}

/// <summary>
/// A queue of its own, written by one background task: the tick only puts the line in a channel. When the database
/// refuses, the batch is tried again a few times and then dropped with a warning: the game goes on.
/// </summary>
public sealed class GmCommandLog : BackgroundService, IGmCommandLog
{
    private const int MAX_BATCH = 100;
    private const int ATTEMPTS = 3;
    private readonly Channel<GmCommandRecord> _channel = Channel.CreateBounded<GmCommandRecord>(
        new BoundedChannelOptions(4096) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<GmCommandLog> _logger;
    private readonly IOptions<GmCommandLogOptions>? _options;
    private readonly TimeProvider _time;
    private long _lost;

    public GmCommandLog(IServiceScopeFactory scopes, ILogger<GmCommandLog> logger,
        IOptions<GmCommandLogOptions>? options = null, TimeProvider? time = null)
    {
        _scopes = scopes;
        _logger = logger;
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The wait before trying a refused batch again</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Lines that were not written (queue full, or the database kept refusing)</summary>
    public long Lost => Interlocked.Read(ref _lost);

    public void Record(GmCommandRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_channel.Writer.TryWrite(record)) return;
        if (Interlocked.Increment(ref _lost) == 1 || _lost % 1000 == 0)
        {
            _logger.LogWarning("The GM command log is full or stopped: {Lost} lines lost", Lost);
        }
    }

    /// <summary>Ends the input and waits until what was recorded is written (or given up)</summary>
    public async Task DrainAsync(CancellationToken token = default)
    {
        _channel.Writer.TryComplete();
        if (ExecuteTask is { } task) await task.WaitAsync(token);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Writer.TryComplete(); // what is queued is written before the host goes on
        await base.StopAsync(cancellationToken);
    }

    /// <summary>Removes the lines older than the retention; returns how many. Does nothing when the retention is 0</summary>
    public async Task<int> PurgeAsync(CancellationToken token = default)
    {
        var days = _options?.Value.RetentionDays ?? 0;
        if (days <= 0) return 0;
        var limit = _time.GetUtcNow().UtcDateTime.AddDays(-days);
        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
            return await db.GmCommandLog.Where(x => x.OccurredAt < limit).ExecuteDeleteAsync(token);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "The GM command log could not be purged");
            return 0;
        }
    }

    private async Task PurgeLoopAsync(CancellationToken token)
    {
        if ((_options?.Value.RetentionDays ?? 0) <= 0) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(24), _time);
        try
        {
            do
            {
                await PurgeAsync(token);
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var purge = PurgeLoopAsync(stoppingToken);
        var batch = new List<GmCommandRecord>(MAX_BATCH);
        var reader = _channel.Reader;
        // not cancelled by the stop: the end of the channel ends it, so the last lines are written
        while (await reader.WaitToReadAsync(CancellationToken.None))
        {
            batch.Clear();
            while (batch.Count < MAX_BATCH && reader.TryRead(out var record)) batch.Add(record);
            await WriteAsync(batch);
        }

        await purge;
    }

    private async Task WriteAsync(List<GmCommandRecord> batch)
    {
        for (var attempt = 1;; attempt++)
        {
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<GameDbContext>();
                db.GmCommandLog.AddRange(batch.Select(x => new GmCommandLogEntry
                {
                    OccurredAt = x.OccurredAt,
                    AccountId = x.AccountId,
                    PlayerId = x.PlayerId,
                    PlayerName = Trim(x.PlayerName, 64),
                    Command = Trim(x.Command, 64),
                    Arguments = Trim(x.Arguments, 512),
                    Target = x.Target is null ? null : Trim(x.Target, 64),
                    Result = x.Outcome,
                    Detail = x.Detail is null ? null : Trim(x.Detail, 255),
                }));
                await db.SaveChangesAsync(CancellationToken.None);
                return;
            }
            catch (Exception e)
            {
                if (attempt >= ATTEMPTS)
                {
                    Interlocked.Add(ref _lost, batch.Count);
                    _logger.LogWarning(e, "{Count} lines of the GM command log were not written", batch.Count);
                    return;
                }

                await Task.Delay(RetryDelay);
            }
        }
    }

    private static string Trim(string value, int max) => value.Length <= max ? value : value[..max];
}
