using QuantumCore.Networking;

namespace QuantumCore.Auth.Packets;

/// <summary>
/// S2-26: the version of a client of ours, sent on the auth connection before the <see cref="LoginRequest"/>. Not a
/// packet of the original protocol (its clients never send 0xF2): an original client sends none and logs in as a
/// legacy client.
/// </summary>
[Packet(0xf2, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class ClientVersion
{
    [Field(0)] public ushort Major { get; set; }
    [Field(1)] public ushort Minor { get; set; }
    [Field(2)] public ushort Patch { get; set; }
}
