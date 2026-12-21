using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.Packets.General;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Exchange;

/// <summary>What the server tells the trade window (EXCHANGE_SUBHEADER_GC_*; 8 and 9 are the won, not defined here)</summary>
public enum ExchangeEvent : byte
{
    /// <summary><see cref="ExchangeReply.Arg1"/> is the VID of the other player</summary>
    Start = 0,

    /// <summary>An item went into slot <see cref="ExchangeReply.Cell"/>: vnum in arg1, count in arg3, sockets and bonuses</summary>
    ItemAdd = 1,

    /// <summary>The item in slot arg1 came out</summary>
    ItemDel = 2,

    /// <summary>The yang offered is arg1</summary>
    GoldAdd = 3,

    /// <summary>arg1 is 1 when accepted, 0 when the acceptance was annulled</summary>
    Accept = 4,

    /// <summary>The window closes (done or cancelled)</summary>
    End = 5,

    /// <summary>The other player is in another trade</summary>
    Already = 6,

    /// <summary>The yang asked is more than the player has</summary>
    LessGold = 7,
}

/// <summary>
/// TPacketGCExchange (GC 42): <c>struct { BYTE header; BYTE sub_header; BYTE is_me; DWORD arg1; TItemPos arg2;
/// DWORD arg3; long alSockets[3]; TPlayerItemAttribute aAttr[7]; }</c> (pack 1, long = 4 bytes in the client,
/// TItemPos = BYTE window_type + WORD cell, TPlayerItemAttribute = BYTE type + short value), 47 bytes.
/// The position is (window 0, cell 65535) when the event has none.
/// </summary>
[Packet(0x2A, EDirection.OUTGOING)]
[PacketGenerator]
public partial class ExchangeReply
{
    /// <summary>The cell of a position that means none (the original's NPOS)</summary>
    public const ushort NoCell = ushort.MaxValue;

    [Field(0)] public ExchangeEvent Event { get; set; }

    /// <summary>1 when the event is about the receiver's own side of the window</summary>
    [Field(1)] public byte IsMe { get; set; }

    [Field(2)] public uint Arg1 { get; set; }
    [Field(3)] public WindowType Window { get; set; } = WindowType.UNKNOWN;
    [Field(4)] public ushort Cell { get; set; } = NoCell;
    [Field(5)] public uint Arg3 { get; set; }
    [Field(6, ArrayLength = 3)] public int[] Sockets { get; set; } = new int[3];

    [Field(7, ArrayLength = 7)]
    public ItemBonus[] Bonuses { get; set; } = new ItemBonus[7]
    {
        new ItemBonus(), new ItemBonus(), new ItemBonus(), new ItemBonus(), new ItemBonus(), new ItemBonus(),
        new ItemBonus()
    };
}
