using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

public class AddFlyTargetingHandler : IGamePacketHandler<AddFlyTargeting>
{
    public Task ExecuteAsync(GamePacketContext<AddFlyTargeting> ctx, CancellationToken token = default)
    {
        Apply(ctx.Connection, ctx.Packet);
        return Task.CompletedTask;
    }

    /// <summary>On the tick once it runs (S1-60, see <see cref="TickPacketHandlers"/>), here otherwise</summary>
    internal static void Apply(IGameConnection connection, AddFlyTargeting packet)
    {
        (connection.Player as PlayerEntity)?.FlyTarget(packet.TargetVid, packet.X, packet.Y, add: true);
    }
}
