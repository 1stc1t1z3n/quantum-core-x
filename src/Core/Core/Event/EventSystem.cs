using QuantumCore.API.Core.Timekeeping;

namespace QuantumCore.Core.Event;

/// <summary>
/// Timed events of one game server. Registered once per host (DI singleton) so several servers in the same process
/// (E2E, Single) each run their own events at their own tick.
/// </summary>
public sealed class EventSystem
{
    private readonly Lock _lock = new();

    private readonly Dictionary<long, Event> _pendingEvents = new();
    private long _nextEventId = 1;

    private readonly List<long> _remove = new();

    /// <summary>Events still pending (the game server's "Events" gauge)</summary>
    public int Count
    {
        get
        {
            lock (_lock) return _pendingEvents.Count;
        }
    }

    /// <summary>
    /// Updates all pending events and call them if needed.
    /// This method isn't thread safe and should be only called once each update cycle.
    /// </summary>
    /// <param name="ctx">Elapsed time since last update call and current timestamp</param>
    public void Update(TickContext ctx)
    {
        lock (_lock)
        {
            foreach (var (id, evt) in _pendingEvents)
            {
                evt.Time -= ctx.Delta;
                if (evt.Time > TimeSpan.Zero)
                {
                    continue;
                }

                var timeout = evt.Callback();
                if (timeout <= TimeSpan.Zero)
                {
                    _remove.Add(id);
                }
                else
                {
                    evt.Time += timeout;
                }
            }

            foreach (var r in _remove)
            {
                _pendingEvents.Remove(r);
            }

            _remove.Clear();
        }
    }

    /// <summary>
    /// Enqueues the given function to be executed in the event loop.
    /// </summary>
    /// <param name="callback">
    /// Function to be called after the given timeout.
    /// If the function returns <see cref="TimeSpan.Zero"/> the event is canceled, otherwise it will be executed again
    /// after the new returned timeout.
    /// </param>
    /// <param name="timeout">
    /// TimeSpan until the event is executed
    /// </param>
    /// <returns>
    /// The enqueued event ID to be used if canceling.
    /// </returns>
    public long EnqueueEvent(Func<TimeSpan> callback, TimeSpan timeout)
    {
        lock (_lock)
        {
            var id = _nextEventId++;
            var evt = new Event(id, timeout) { Callback = callback };
            _pendingEvents[id] = evt;

            return id;
        }
    }

    /// <summary>Time until the event runs next, or null if it is not pending</summary>
    public TimeSpan? Remaining(long eventId)
    {
        lock (_lock)
        {
            return _pendingEvents.TryGetValue(eventId, out var evt) ? evt.Time : null;
        }
    }

    /// <summary>
    /// Cancels the given event for further execution.
    /// </summary>
    /// <param name="eventId">Event ID to cancel</param>
    public void CancelEvent(long eventId)
    {
        lock (_lock)
        {
            _pendingEvents.Remove(eventId);
        }
    }
}