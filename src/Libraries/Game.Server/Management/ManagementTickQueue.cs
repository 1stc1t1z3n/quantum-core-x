using System.Collections.Concurrent;

namespace QuantumCore.Game.Management;

/// <summary>
/// What the management commands do to the world goes through here: the HTTP and worker threads put work in, the tick takes at most
/// <c>Management:Commands:MaxPerTick</c> a tick (the rest waits for the next), so a burst of commands never lengthens a tick.
/// </summary>
public sealed class ManagementTickQueue(int maxPerTick)
{
    private readonly ConcurrentQueue<(Action Work, TaskCompletionSource Done)> _queue = new();

    public int MaxPerTick { get; } = maxPerTick > 0 ? maxPerTick : throw new ArgumentOutOfRangeException(nameof(maxPerTick));
    public int Pending => _queue.Count;

    /// <summary>Completes after the tick ran <paramref name="work"/>; throws what it threw</summary>
    public Task RunAsync(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue((work, done));
        return done.Task;
    }

    /// <summary>Tick thread only</summary>
    public int Drain()
    {
        var ran = 0;
        while (ran < MaxPerTick && _queue.TryDequeue(out var item))
        {
            ran++;
            try
            {
                item.Work();
                item.Done.SetResult();
            }
            catch (Exception e)
            {
                item.Done.SetException(e);
            }
        }

        return ran;
    }
}
