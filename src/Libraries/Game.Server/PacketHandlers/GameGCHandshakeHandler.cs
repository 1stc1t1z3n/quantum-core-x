using QuantumCore.API.Game.Types;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.PluginTypes;
using QuantumCore.Core.Packets;

namespace QuantumCore.Game.PacketHandlers;

[PacketPhase(EPhase.HANDSHAKE, EPhase.LOGIN, EPhase.SELECT, EPhase.LOADING, EPhase.GAME)]
public class GameGcHandshakeHandler : IGamePacketHandler<GcHandshake>
{
    public Task ExecuteAsync(GamePacketContext<GcHandshake> ctx, CancellationToken token = default)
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
