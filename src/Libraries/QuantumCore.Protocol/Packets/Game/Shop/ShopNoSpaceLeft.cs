using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Shop;

/// <summary>
/// TPacketGCShop with SHOP_SUBHEADER_GC_INVENTORY_FULL: <c>struct { BYTE header; WORD size; BYTE subheader; }</c> (pack 1), 4 bytes;
/// the subheader comes after the size
/// </summary>
[Packet(0x26, EDirection.OUTGOING)]
[SubPacket(0x07, 1)]
[PacketGenerator]
public partial class ShopNoSpaceLeft
{
    [Field(0)] public ushort Size => (ushort)GetSize();
}
