namespace QuantumCore.Core.Event;

public class Event
{
    public long Id { get; }
    public required Func<TimeSpan> Callback { get; init; }
    public TimeSpan Time { get; set; }

    /// <summary>When it runs again if the callback throws; zero: never</summary>
    public TimeSpan RetryAfter { get; init; }

    public Event(long id, TimeSpan timeout)
    {
        Id = id;
        Time = timeout;
    }
}
