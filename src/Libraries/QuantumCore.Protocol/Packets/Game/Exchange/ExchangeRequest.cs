using QuantumCore.API.Game.Types.Items;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Exchange;

/// <summary>What the client asks in the trade window (EXCHANGE_SUBHEADER_CG_*; 6 is the won, not defined here)</summary>
public enum ExchangeAction : byte
{
    /// <summary><see cref="ExchangeRequest.Arg1"/> is the VID of the other player</summary>
    Start = 0,

    /// <summary>The item at <see cref="ExchangeRequest.Window"/>/<see cref="ExchangeRequest.Cell"/> goes to the window slot <see cref="ExchangeRequest.Slot"/></summary>
    ItemAdd = 1,

    /// <summary><see cref="ExchangeRequest.Arg1"/> is the window slot of the item</summary>
    ItemDel = 2,

    /// <summary><see cref="ExchangeRequest.Arg1"/> is the amount of yang</summary>
    GoldAdd = 3,
    Accept = 4,
    Cancel = 5,
}

/// <summary>
/// TPacketCGExchange (CG 27): <c>struct { BYTE header; BYTE sub_header; DWORD arg1; BYTE arg2; TItemPos Pos; }</c>
/// (pack 1, TItemPos = BYTE window_type + WORD cell), 10 bytes and the sequence byte. Every subheader has the same
/// layout; the fields it does not use are read and ignored.
/// </summary>
[Packet(0x1B, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class ExchangeRequest
{
    [Field(0)] public ExchangeAction Action { get; set; }
    [Field(1)] public uint Arg1 { get; set; }

    /// <summary>arg2: the slot of the trade window an added item goes to (4 columns, 3 rows)</summary>
    [Field(2)] public byte Slot { get; set; }

    [Field(3)] public WindowType Window { get; set; }
    [Field(4)] public ushort Cell { get; set; }
}
