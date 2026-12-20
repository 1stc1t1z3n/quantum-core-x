using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

public class TargetChangeHandler : IGamePacketHandler<TargetChange>
{
    private readonly ILogger<TargetChangeHandler> _logger;

    public TargetChangeHandler(ILogger<TargetChangeHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<TargetChange> ctx, CancellationToken token = default)
    {
        Apply(ctx.Connection, ctx.Packet, _logger);
        return Task.CompletedTask;
    }

    /// <summary>On the tick once it runs (S1-60, see <see cref="TickPacketHandlers"/>), here otherwise</summary>
    internal static void Apply(IGameConnection connection, TargetChange packet, ILogger logger)
    {
        var player = connection.Player;
        if (player is null)
        {
            logger.LogWarning("Target Change without having a player instance");
            TickPacketHandlers.Close(connection);
            return;
        }

        var entity = player.Map?.GetEntity(packet.TargetVid);
        if (entity is null)
        {
            return;
        }

        player.Target?.TargetedBy.Remove(player);
        player.Target = entity;
        entity.TargetedBy.Add(player);
        player.SendTarget();
    }
}
