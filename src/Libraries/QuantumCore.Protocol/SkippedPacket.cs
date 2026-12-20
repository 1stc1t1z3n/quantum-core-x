namespace QuantumCore.Networking;

/// <summary>
/// SEC-04: what the reader yields for a packet it read past by size (<see cref="OriginalClientPackets"/>), so the
/// connection counts it in its packet limits (S2-35) without handing it to a handler. One per header, made once.
/// </summary>
public sealed class SkippedPacket
{
    private static readonly SkippedPacket[] ByHeader =
        Enumerable.Range(0, byte.MaxValue + 1).Select(h => new SkippedPacket((byte)h)).ToArray();

    private SkippedPacket(byte header) => Header = header;

    public byte Header { get; }

    public static SkippedPacket For(byte header) => ByHeader[header];
}
