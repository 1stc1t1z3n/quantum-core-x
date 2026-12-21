namespace QuantumCore.Game;

/// <summary>
/// The duration of the last ticks, written by the tick thread and read by the management API. A reader may see a tick or two
/// out of date; it never blocks the tick (a plain array, no lock) and never touches the world.
/// </summary>
public sealed class TickStats
{
    private const int Size = 1024; // about ten seconds at 100 Hz
    private readonly double[] _ms = new double[Size];
    private long _count;
    private OnlineSnapshot _online = new(DateTime.MinValue, []);

    /// <summary>The players in the game as the tick last saw them (at most about a second old)</summary>
    public OnlineSnapshot Online => Volatile.Read(ref _online);

    /// <summary>Tick thread only</summary>
    public void PublishOnline(OnlineSnapshot snapshot) => Volatile.Write(ref _online, snapshot);

    /// <summary>Tick thread only</summary>
    public void Record(double milliseconds)
    {
        var n = Volatile.Read(ref _count);
        _ms[n % Size] = milliseconds;
        Volatile.Write(ref _count, n + 1);
    }

    /// <summary>The 99th percentile of the recent ticks, or null before there is one</summary>
    public double? P99()
    {
        var n = (int)Math.Min(Volatile.Read(ref _count), Size);
        if (n == 0) return null;
        var copy = new double[n];
        Array.Copy(_ms, copy, n);
        Array.Sort(copy);
        return copy[Math.Min(n - 1, (int)(n * 0.99))];
    }
}

/// <summary>The ids of the characters in the game, sorted, and when the tick took them</summary>
public sealed class OnlineSnapshot(DateTime atUtc, uint[] sortedPlayers)
{
    public DateTime AtUtc { get; } = atUtc;
    public int Count => sortedPlayers.Length;
    public bool Contains(uint id) => Array.BinarySearch(sortedPlayers, id) >= 0;
}
