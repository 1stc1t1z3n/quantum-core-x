using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

[Packet(0xFE, EDirection.INCOMING)]
[PacketGenerator]
public partial class Pong
{
}
