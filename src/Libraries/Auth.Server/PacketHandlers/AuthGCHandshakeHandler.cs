using QuantumCore.API.Game.Types;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.PluginTypes;
using QuantumCore.Core.Packets;

namespace QuantumCore.Auth.PacketHandlers;

[PacketPhase(EPhase.HANDSHAKE, EPhase.AUTH)]
public class AuthGcHandshakeHandler : IAuthPacketHandler<GcHandshake>
{
    public Task ExecuteAsync(AuthPacketContext<GcHandshake> ctx, CancellationToken token = default)
    {
        ctx.Connection.HandleHandshake(new GcHandshakeData
        {
            Delta = TimeSpan.FromMilliseconds(ctx.Packet.Delta),
            Handshake = ctx.Packet.Handshake,
            Time = TimeSpan.FromMilliseconds(ctx.Packet.Time)
        });
        return Task.CompletedTask;
    }
}
