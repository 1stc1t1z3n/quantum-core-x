namespace QuantumCore.Core.Networking;

public enum PacketVerdict
{
    Accept,

    /// <summary>Over the limit of the connection or of the header: the packet is not handled</summary>
    Drop,

    /// <summary>Over <see cref="PacketLimitOptions.CloseAtPerSecond"/>: the connection closes</summary>
    Close
}

/// <summary>
/// S2-35: counts the packets of one connection in a fixed window of one second, before any handler. Only the
/// connection's read loop calls it, so it needs no lock; the counters are allocated once, so a packet costs no
/// allocation. ponytail: a fixed window lets up to twice a limit through across its edge; a sliding window if that
/// ever matters (the limits have a wide margin).
/// </summary>
public sealed class PacketRateLimiter
{
    private readonly TimeProvider _time;
    private readonly int _perSecond;
    private readonly int _closeAt;
    private readonly int[] _headerLimits;
    private readonly int[] _headerCounts = new int[byte.MaxValue + 1];
    private long _windowStart;
    private int _count;

    public PacketRateLimiter(PacketLimitOptions options, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);
        _time = time;
        _perSecond = Math.Max(0, options.PerSecond);
        _closeAt = Math.Max(0, options.CloseAtPerSecond);
        _headerLimits = options.HeaderLimits();
        _windowStart = time.GetTimestamp();
    }

    /// <summary>Packets dropped in the current window: 1 for the first one (to log once a window)</summary>
    public int DroppedInWindow { get; private set; }

    /// <param name="header">The packet's header, or null when unknown: then only the limits of the connection</param>
    public PacketVerdict Check(byte? header)
    {
        var now = _time.GetTimestamp();
        if (now - _windowStart >= _time.TimestampFrequency)
        {
            _windowStart = now;
            _count = 0;
            DroppedInWindow = 0;
            Array.Clear(_headerCounts);
        }

        _count++;
        if (_closeAt > 0 && _count > _closeAt) return PacketVerdict.Close;

        var accepted = (_perSecond == 0 || _count <= _perSecond) &&
                       (header is not { } h || _headerLimits[h] == 0 || ++_headerCounts[h] <= _headerLimits[h]);
        if (accepted) return PacketVerdict.Accept;

        DroppedInWindow++;
        return PacketVerdict.Drop;
    }
}
