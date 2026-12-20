using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

/// <summary>
/// TPacketGCOwnership (GC 0x3E, S2-08): <see cref="OwnerVid"/>'s client now syncs the position of
/// <see cref="VictimVid"/>; 0 releases it. Header, DWORD dwOwnerVID, DWORD dwVictimVID.
/// </summary>
[Packet(0x3E, EDirection.OUTGOING)]
[PacketGenerator]
public partial class SyncOwnership
{
    [Field(0)] public uint OwnerVid { get; set; }
    [Field(1)] public uint VictimVid { get; set; }
}
