using QuantumCore.API.Game.Types.Items;
using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

/// <summary>Using one item on another, e.g. a metin stone on a weapon (TPacketCGItemUseToItem)</summary>
[Packet(0x3c, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class ItemUseToItem
{
    [Field(0)] public WindowType SourceWindow { get; set; }
    [Field(1)] public ushort SourcePosition { get; set; }
    [Field(2)] public WindowType TargetWindow { get; set; }
    [Field(3)] public ushort TargetPosition { get; set; }
}
