using QuantumCore.API.Game.Types.Items;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

/// <summary>
/// HEADER_CG_ITEM_DROP2 (20). The original client is built with ENABLE_CHEQUE_SYSTEM, so the packet carries the won
/// (cheque) between gold and count: <c>struct { BYTE header; TItemPos Cell; DWORD gold; DWORD cheque; BYTE count; }</c>
/// (pack 1, TItemPos = BYTE window_type + WORD cell), 13 bytes plus the sequence byte.
/// </summary>
[Packet(0x14, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class ItemDrop
{
    [Field(0)] public WindowType Window { get; set; }

    [Field(1)] public ushort Position { get; set; }

    [Field(2)] public uint Gold { get; set; }

    [Field(3)] public uint Won { get; set; }

    [Field(4)] public byte Count { get; set; }
}
