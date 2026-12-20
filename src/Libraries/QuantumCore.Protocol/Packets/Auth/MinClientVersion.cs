using QuantumCore.Networking;

namespace QuantumCore.Auth.Packets;

/// <summary>
/// S2-26: the least client version the server takes, sent before the <see cref="LoginFailed"/> "VERSION" to a client
/// that sent its <see cref="ClientVersion"/> below it, so it can say which version to install. Never sent to a client
/// that sent no version: an original client does not know this header.
/// </summary>
[Packet(0xf2, EDirection.OUTGOING)]
[PacketGenerator]
public partial class MinClientVersion
{
    [Field(0)] public ushort Major { get; set; }
    [Field(1)] public ushort Minor { get; set; }
    [Field(2)] public ushort Patch { get; set; }
}
