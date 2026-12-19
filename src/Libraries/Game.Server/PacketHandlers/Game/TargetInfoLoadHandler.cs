using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;

namespace QuantumCore.Game.PacketHandlers.Game;

public class TargetInfoLoadHandler : IGamePacketHandler<TargetInfoLoad>
{
    public Task ExecuteAsync(GamePacketContext<TargetInfoLoad> ctx, CancellationToken token = default)
    {
        return Task.CompletedTask;
    }
}
