using QuantumCore.Game.Packets.General;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Shop;

public class ShopItem
{
    [Field(0)] public uint ItemId { get; set; }

    // DWORD: the client has ENABLE_FULL_YANG off (Locale_inc.h), so packet_shop_item is 47 bytes
    [Field(1)] public uint Price { get; set; }

    // ENABLE_CHEQUE_SYSTEM adds DWORD cheque between price and count
    [Field(2)] public uint Cheque { get; set; }

    [Field(3)] public byte Count { get; set; }

    [Field(4)] public byte Position { get; set; }

    [Field(5, ArrayLength = 3)] public uint[] Sockets { get; set; } = new uint[3];

    [Field(6, ArrayLength = 7)] public ItemBonus[] Bonuses { get; set; } = new ItemBonus[7];
}
