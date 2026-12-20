using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

/// <summary>
/// One item the selected monster can drop (TPacketGCTargetInfo, 14 bytes):
/// header, DWORD dwVID, DWORD race, DWORD dwVnum, BYTE count. One packet per item.
/// </summary>
[Packet(0x3A, EDirection.OUTGOING)]
[PacketGenerator]
public partial class TargetInfo
{
    [Field(0)] public uint Vid { get; set; }
    [Field(1)] public uint Race { get; set; }
    [Field(2)] public uint ItemVnum { get; set; }
    [Field(3)] public byte Count { get; set; }
}
