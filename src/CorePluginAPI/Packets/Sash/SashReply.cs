using QuantumCore.API.Game.Types.Items;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Sash;

/// <summary>What the server tells the sash window (F2-04)</summary>
public enum SashEvent : byte
{
    Open = 0,
    Close = 1,

    /// <summary>An item went in: its slot and cell, the price and, with both in, the result</summary>
    Added = 2,

    /// <summary>An item came out; slot 0 takes both out</summary>
    Removed = 3,

    /// <summary>Done; <see cref="SashReply.MaxAbsorption"/> is 100 (combined), 0 (failed) or 1 (absorbed)</summary>
    Refined = 4,
}

/// <summary>
/// TPacketSash from the server (GC 215), the same struct as <see cref="SashRequest"/>: <c>struct { BYTE header;
/// BYTE subheader; bool bWindow; DWORD dwPrice; BYTE bPos; TItemPos tPos; DWORD dwItemVnum; DWORD dwMinAbs;
/// DWORD dwMaxAbs; }</c> (pack 1), 23 bytes
/// </summary>
[Packet(0xD7, EDirection.OUTGOING)]
[PacketGenerator]
public partial class SashReply
{
    [Field(0)] public SashEvent Event { get; set; }

    /// <summary>1 for the combination window, 0 for the absorption one</summary>
    [Field(1)] public byte Combination { get; set; }

    [Field(2)] public uint Price { get; set; }
    [Field(3)] public byte Slot { get; set; }
    [Field(4)] public WindowType ItemWindow { get; set; } = WindowType.INVENTORY;
    [Field(5)] public ushort ItemCell { get; set; }
    [Field(6)] public uint ResultVnum { get; set; }
    [Field(7)] public uint MinAbsorption { get; set; }
    [Field(8)] public uint MaxAbsorption { get; set; }
}
