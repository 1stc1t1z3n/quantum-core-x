using QuantumCore.API.Game.Types;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

/// <summary>
/// HEADER_GC_RESPOND_CHANNELSTATUS: <c>BYTE header; int nSize;</c> then <c>TChannelStatus { short nPort; BYTE bStatus; }</c>
/// × nSize, then <c>BYTE bSuccess</c>. nSize is the number of channels, not the packet size.
/// </summary>
[Packet(0xD2, EDirection.OUTGOING)]
[PacketGenerator]
public partial class ServerStatusPacket
{
    [Field(0, IsCount = true)] public uint Size => (uint)Statuses.Length;

    [Field(1)] public ServerStatus[] Statuses { get; set; } = Array.Empty<ServerStatus>();

    [Field(2)] public byte IsSuccess { get; set; }
}

public class ServerStatus
{
    [Field(0)] public short Port { get; set; }

    [Field(1)] public EServerStatus Status { get; set; }
}
