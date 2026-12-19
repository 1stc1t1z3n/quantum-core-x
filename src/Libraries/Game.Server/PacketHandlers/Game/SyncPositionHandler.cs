using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;

namespace QuantumCore.Game.PacketHandlers.Game;

public class SyncPositionHandler : IGamePacketHandler<SyncPosition>
{
    public Task ExecuteAsync(GamePacketContext<SyncPosition> ctx, CancellationToken token = default)
        => Task.CompletedTask;
}
