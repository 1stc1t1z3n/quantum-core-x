using QuantumCore.API;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers;

[PacketPhase(EPhase.HANDSHAKE, EPhase.LOGIN)]
public class StateCheckPacketHandler : IGamePacketHandler<StateCheckPacket>
{
    public Task ExecuteAsync(GamePacketContext<StateCheckPacket> ctx, CancellationToken token = default)
    {
        ctx.Connection.Send(new ServerStatusPacket
        {
            Statuses =
            [
                new ServerStatus
                {
                    Port = (short)ctx.Connection.Server.Port,
                    Status = EServerStatus.ONLINE
                }
            ],
            IsSuccess = 1
        });
        return Task.CompletedTask;
    }
}