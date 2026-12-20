using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ShootHandler : IGamePacketHandler<Shoot>
{
    private readonly PvpManager _pvp;

    public ShootHandler(PvpManager pvp)
    {
        _pvp = pvp;
    }

    public Task ExecuteAsync(GamePacketContext<Shoot> ctx, CancellationToken token = default)
    {
        Apply(ctx.Connection, ctx.Packet, _pvp);
        return Task.CompletedTask;
    }

    /// <summary>On the tick once it runs (S1-60, see <see cref="TickPacketHandlers"/>), here otherwise</summary>
    internal static void Apply(IGameConnection connection, Shoot packet, PvpManager pvp)
    {
        (connection.Player as PlayerEntity)?.Shoot(packet.Type, pvp);
    }
}
