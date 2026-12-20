using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

/// <summary>
/// TPacketGCSyncPosition (GC 0x05, S2-08): the positions a client synced (knockback), sent on to the players around
/// it. Same layout as <see cref="SyncPosition"/>: header, WORD wSize, then N x {DWORD dwVID, long lX, long lY}.
/// </summary>
[Packet(0x05, EDirection.OUTGOING)]
[PacketGenerator]
public partial class SyncPositionOut
{
    [Field(0)] public ushort Size => (ushort)(Data.Length + 3);
    public byte[] Data { get; set; } = [];
}
