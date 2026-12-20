using QuantumCore.API.Game.Types.Items;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Sash;

/// <summary>What the client asks in the sash window (F2-04): close, put an item in, take it out, refine</summary>
public enum SashAction : byte
{
    Close = 0,
    Add = 1,
    Remove = 2,
    Refine = 3,
}

/// <summary>
/// TPacketSash from the client (CG 211). <c>struct { BYTE header; BYTE subheader; bool bWindow; DWORD dwPrice;
/// BYTE bPos; TItemPos tPos; DWORD dwItemVnum; DWORD dwMinAbs; DWORD dwMaxAbs; }</c> (pack 1, TItemPos =
/// BYTE window_type + WORD cell), 23 bytes and the sequence byte. Only the subheader, bPos and tPos mean
/// anything here: the rest is what the server sends back, so it is read and ignored.
/// </summary>
[Packet(0xD3, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class SashRequest
{
    [Field(0)] public SashAction Action { get; set; }
    [Field(1)] public byte Combination { get; set; }
    [Field(2)] public uint Price { get; set; }

    /// <summary>The window slot: 0 (the sash), 1 (the other item) or 255 (the first free one)</summary>
    [Field(3)] public byte Slot { get; set; }

    [Field(4)] public WindowType ItemWindow { get; set; }
    [Field(5)] public ushort ItemCell { get; set; }
    [Field(6)] public uint ResultVnum { get; set; }
    [Field(7)] public uint MinAbsorption { get; set; }
    [Field(8)] public uint MaxAbsorption { get; set; }
}
