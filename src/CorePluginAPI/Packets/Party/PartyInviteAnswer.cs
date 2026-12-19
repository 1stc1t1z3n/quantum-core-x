using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Party;

[Packet(0x49, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class PartyInviteAnswer
{
    [Field(0)] public uint LeaderVid { get; set; }
    [Field(1)] public byte Accept { get; set; }
}
