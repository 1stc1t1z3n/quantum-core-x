using QuantumCore.API.Game.Types;

namespace QuantumCore.API.PluginTypes;

/// <summary>
/// Phases in which the dispatcher (<c>ServerBase.CallListenerAsync</c>) hands the packet to this handler, like
/// the per-phase input processors of the original server. A handler without it is accepted only in
/// <see cref="EPhase.GAME"/>. Out of phase: before login the connection is closed, after login the packet is
/// dropped (the client can still have packets in flight across a phase change).
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = true)]
public sealed class PacketPhaseAttribute(params EPhase[] phases) : Attribute
{
    public EPhase[] Phases { get; } = phases;
}
