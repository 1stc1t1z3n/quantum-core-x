using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Party;

[Packet(0x4E, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class PartyParameterIn
{
    [Field(0)] public byte DistributeMode { get; set; }
}
