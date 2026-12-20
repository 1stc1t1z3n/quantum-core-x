using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Guild;

/// <summary>
/// TPacketGCGuild with GUILD_SUBHEADER_GC_ADD (4): <c>BYTE header; WORD size; BYTE subheader;</c> then DWORD pid
/// (pack 1). Like every guild packet the subheader comes after the WORD, and a server packet has no sequence byte.
/// </summary>
[Packet(0x4B, EDirection.OUTGOING)]
[SubPacket(0x04, 1)]
[PacketGenerator]
public partial class GuildMemberAddPacket
{
    [Field(0)] public ushort Unused { get; set; }
    [Field(1)] public uint PlayerId { get; set; }
}
