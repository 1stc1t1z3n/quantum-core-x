using System.Collections.Concurrent;
using System.Diagnostics;
using QuantumCore.Game.World.Entities;
namespace QuantumCore.Game;

/// <summary>
/// The game's tick thread (ADR-001). <see cref="GameServer"/> marks it while the tick runs; with no tick running
/// (unit tests, a server not started) nothing is queued and the handlers run where they are called, as before.
/// </summary>
internal sealed class SimulationThread
{
    private int _id;

    /// <summary>
    /// The players with something in their <see cref="PlayerInbox"/>, once each (S1-60): the tick visits only these.
    /// A queue that stays small reuses its segment, so it does not allocate once warm.
    /// </summary>
    public ConcurrentQueue<PlayerEntity> Pending { get; } = new();

    /// <summary>
    /// Rare work from any thread for the tick: a GM command on another player or on monsters, a warp. Many
    /// producers, unlike a <see cref="PlayerInbox"/>.
    /// ponytail: a closure per call; fine for commands, not for packets (those go through the inbox)
    /// </summary>
    public ConcurrentQueue<Action> Posted { get; } = new();

    /// <summary>S2-01: the connections this tick sent something to, once each (tick thread only)</summary>
    public List<GameConnection> Unsent { get; } = [];

    /// <summary>S2-01: at the end of the tick, one write per connection with all it got; the writes are off the tick</summary>
    public void SendUnsent()
    {
        foreach (var connection in Unsent) connection.SendTick();
        Unsent.Clear();
    }

    /// <summary>The tick is running: the work that belongs to it is queued for it</summary>
    public bool IsRunning => Volatile.Read(ref _id) != 0;

    /// <summary>The caller is the tick thread</summary>
    public bool IsCurrent => Volatile.Read(ref _id) == Environment.CurrentManagedThreadId;

    public void Enter() => Volatile.Write(ref _id, Environment.CurrentManagedThreadId);

    /// <summary>The tick stopped: what was posted to it and not run yet runs here, or its awaiters would wait forever</summary>
    public void Exit()
    {
        Volatile.Write(ref _id, 0);
        RunPostedHere();
    }

    private readonly TickSynchronizationContext _context;

    public SimulationThread() => _context = new TickSynchronizationContext(this);

    /// <summary>
    /// S1-60 step 3: runs async work (a packet handler, a logout) on the tick. Its synchronous parts run on the tick
    /// thread; at each await it lets the tick go, and it comes back to the tick after (a synchronization context
    /// for this work only: the tick itself has none). Nothing blocks the tick (rule 2), and the world is only
    /// touched there (rule 1). With no tick running it runs where it is called, as before.
    /// ponytail: a few objects per call (closures, the completion); for the rare packets, not for movement or
    /// combat, which go through the player's inbox
    /// </summary>
    public Task RunAsync(Func<Task> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (!IsRunning) return work();
        if (IsCurrent) return RunHereAsync(work);

        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            Task task;
            try
            {
                task = RunHereAsync(work);
            }
            catch (Exception e)
            {
                task = Task.FromException(e);
            }

            _ = task.ContinueWith(static (t, d) => ((TaskCompletionSource)d!).TrySetFromTask(t), done,
                CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        });
        return done.Task;
    }

    /// <summary>
    /// Debug builds: throws when the tick runs and this is another thread. On the paths only the tick may take
    /// (spawn, despawn, placement, the inboxes): a race found by a test instead of a corrupted world in production.
    /// Each failure is also kept in <see cref="FailedChecks"/>: a handler's caller only logs what it throws.
    /// </summary>
    [Conditional("DEBUG")]
    public void AssertTick([System.Runtime.CompilerServices.CallerMemberName] string what = "")
    {
        if (IsRunning && !IsCurrent)
        {
            var failure =
                $"{what} ran on thread {Environment.CurrentManagedThreadId}, not on the tick ({Volatile.Read(ref _id)})";
            FailedChecks.Enqueue(failure);
            throw new InvalidOperationException(failure);
        }
    }

    /// <summary>The debug checks that failed (<see cref="AssertTick"/>), for the tests: empty in Release</summary>
    internal ConcurrentQueue<string> FailedChecks { get; } = new();

    private Task RunHereAsync(Func<Task> work)
    {
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(_context);
        try
        {
            return work();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private void Post(Action action)
    {
        Posted.Enqueue(action);
        // the tick stopped between the check and the enqueue: nobody else drains it now
        if (!IsRunning) RunPostedHere();
    }

    private void RunPostedHere()
    {
        while (Posted.TryDequeue(out var action))
        {
            try
            {
                action();
            }
#pragma warning disable CA1031 // the tick's own drain (World) logs these; here, after it stopped, none is left to
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }
    }

    /// <summary>Brings the continuations of <see cref="RunAsync"/>'s work back to the tick</summary>
    private sealed class TickSynchronizationContext(SimulationThread tick) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            if (!tick.IsRunning)
            {
                ThreadPool.UnsafeQueueUserWorkItem(static s => s.d(s.state), (d, state), preferLocal: false);
                return;
            }

            tick.Post(() =>
            {
                var previous = Current;
                SetSynchronizationContext(this);
                try
                {
                    d(state);
                }
                finally
                {
                    SetSynchronizationContext(previous);
                }
            });
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}
