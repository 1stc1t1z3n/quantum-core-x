using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Refine;

/// <summary>One material of the refine window: the client's <c>TMaterial { DWORD vnum; DWORD count; }</c></summary>
public class RefineMaterial
{
    [Field(0)] public uint Vnum { get; set; }
    [Field(1)] public uint Count { get; set; }
}

/// <summary>
/// The refine window the client opens (GC 119, TPacketGCRefineInformationNew): <c>struct { BYTE header; BYTE type;
/// BYTE pos; TRefineTable refine_table; }</c> with <c>TRefineTable { DWORD src_vnum; DWORD result_vnum; BYTE
/// material_count; int cost; int prob; TMaterial materials[5]; }</c> (pack 1), 60 bytes. The client shows
/// <c>Probability</c> as a percentage and <c>Cost</c> in yang as sent, and answers with a <see cref="RefineRequest"/>.
/// </summary>
[Packet(0x77, EDirection.OUTGOING)]
[PacketGenerator]
public partial class RefineInformation
{
    public const int MATERIALS = 5;

    /// <summary>What the client warns about: 0 the blacksmith, 2 a blessing scroll (the item goes down), 3 destroys, 5 no warning (it cannot fail)</summary>
    [Field(0)] public byte Type { get; set; }

    [Field(1)] public byte Position { get; set; }
    [Field(2)] public uint SourceVnum { get; set; }
    [Field(3)] public uint ResultVnum { get; set; }
    [Field(4)] public byte MaterialCount { get; set; }
    [Field(5)] public int Cost { get; set; }
    [Field(6)] public int Probability { get; set; }

    [Field(7, ArrayLength = MATERIALS)]
    public RefineMaterial[] Materials { get; set; } = new RefineMaterial[5]
    {
        new RefineMaterial(), new RefineMaterial(), new RefineMaterial(), new RefineMaterial(), new RefineMaterial()
    };
}
