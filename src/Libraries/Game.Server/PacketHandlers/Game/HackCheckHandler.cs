using QuantumCore.API.Game.Types;
using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;

namespace QuantumCore.Game.PacketHandlers.Game;

[PacketPhase(EPhase.LOGIN, EPhase.SELECT, EPhase.LOADING, EPhase.GAME)]
public class HackCheckHandler : IGamePacketHandler<HackCheck>
{
    public Task ExecuteAsync(GamePacketContext<HackCheck> ctx, CancellationToken token = default)
        => Task.CompletedTask;
}
