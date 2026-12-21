using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Core.Utils;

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

    private readonly List<Event> _due = new(); // of the running tick
    private readonly ILogger _logger;
    private readonly RepeatedErrors<MethodInfo> _errors = new();

    public EventSystem(ILogger<EventSystem>? logger = null)
    {
        _logger = logger ?? NullLogger<EventSystem>.Instance;
    }

    /// <summary>Events still pending (the game server's "Events" gauge)</summary>
    public int Count
    {
        get
        {
            lock (_lock) return _pendingEvents.Count;
        }
    }

    /// <summary>
    /// Updates all pending events and calls the ones that are due, each on its own: one that throws is logged and does
    /// not stop the others. A callback may enqueue and cancel events: a new one counts from the next tick, a cancelled
    /// one does not run any more, not even later in this same tick.
    /// This method isn't thread safe and should be only called once each update cycle.
    /// </summary>
    /// <param name="ctx">Elapsed time since last update call and current timestamp</param>
    // ponytail: every event is visited on every tick (25 us with 20 000). A priority queue by due time if they grow far past that
    public void Update(TickContext ctx)
    {
        _due.Clear();
        lock (_lock)
        {
            foreach (var evt in _pendingEvents.Values)
            {
                evt.Time -= ctx.Delta;
                if (evt.Time <= TimeSpan.Zero) _due.Add(evt);
            }
        }

        // outside the lock: the callbacks take others (the connections' ping lock, the duels' one)
        foreach (var evt in _due)
        {
            lock (_lock)
            {
                if (!_pendingEvents.ContainsKey(evt.Id)) continue; // cancelled after it came due
            }

            TimeSpan timeout;
            try
            {
                timeout = evt.Callback();
            }
            catch (Exception e)
            {
                LogFailure(e, evt);
                timeout = evt.RetryAfter;
            }

            lock (_lock)
            {
                if (timeout > TimeSpan.Zero) evt.Time += timeout;
                else _pendingEvents.Remove(evt.Id);
            }
        }
    }

    private void LogFailure(Exception e, Event evt)
    {
        var method = evt.Callback.Method;
        if (!_errors.ShouldLog(method, out var suppressed)) return;
        _logger.LogError(e,
            "Event {Id} ({Class}.{Method}) failed and {Outcome} ({Suppressed} more of these since the last log)", evt.Id,
            method.DeclaringType, method.Name,
            evt.RetryAfter > TimeSpan.Zero ? $"runs again in {evt.RetryAfter}" : "was removed", suppressed);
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
    /// <param name="retryAfter">
    /// When to run the callback again if it throws. By default it does not run again: it stopped halfway, and only its
    /// writer knows whether a second run repeats what the first one did. Give it for what must not vanish (a ping).
    /// </param>
    /// <returns>
    /// The enqueued event ID to be used if canceling.
    /// </returns>
    public long EnqueueEvent(Func<TimeSpan> callback, TimeSpan timeout, TimeSpan retryAfter = default)
    {
        lock (_lock)
        {
            var id = _nextEventId++;
            var evt = new Event(id, timeout) { Callback = callback, RetryAfter = retryAfter };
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