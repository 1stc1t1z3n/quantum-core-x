using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ClickNpcHandler : IGamePacketHandler<ClickNpc>
{
    private readonly ILogger<ClickNpcHandler> _logger;

    public ClickNpcHandler(ILogger<ClickNpcHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<ClickNpc> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return Task.CompletedTask;
        }

        var entity = player.Map?.GetEntity(ctx.Packet.Vid);
        if (entity is null)
        {
            return Task.CompletedTask; // stale or unknown VID (e.g. the NPC just despawned): ignore, like the original
        }

        // Not awaited: a dialog waits for answers this connection still has to read
        GameEventManager.RunWithoutWaiting(GameEventManager.OnNpcClickAsync(entity.EntityClass, player, entity.Vid),
            _logger);
        return Task.CompletedTask;
    }
}
