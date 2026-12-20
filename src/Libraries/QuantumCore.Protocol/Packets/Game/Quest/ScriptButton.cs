using QuantumCore.Networking;

namespace QuantumCore.API.Packets.Quest;

/// <summary>
/// Click on a quest letter (TPacketCGScriptButton). With bit 31 set the client asks for the letter's info,
/// without it the letter was clicked; during a quest confirmation it is the timeout.
/// </summary>
[Packet(0x42, EDirection.INCOMING, Sequence = true)]
[PacketGenerator]
public partial class ScriptButton
{
    [Field(0)] public uint Index { get; set; }
}
