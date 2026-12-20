using QuantumCore.Networking;

namespace QuantumCore.API.Packets;

/// <summary>
/// TPacketGCFlyTargeting with HEADER_GC_ADD_FLY_TARGETING: one more arrow of a shot at several targets, shown to the
/// players around (<see cref="ProjectilePacket"/> is the first)
/// </summary>
[Packet(0x45, EDirection.OUTGOING)]
[PacketGenerator]
public partial class AddProjectilePacket
{
    public uint Shooter { get; set; }
    public uint Target { get; set; }
    public int TargetX { get; set; }
    public int TargetY { get; set; }
}
