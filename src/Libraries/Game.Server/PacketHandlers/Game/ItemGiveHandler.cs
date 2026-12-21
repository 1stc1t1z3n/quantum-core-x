using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ItemGiveHandler : IGamePacketHandler<ItemGive>
{
    /// <summary>Same as the original (CHARACTER::CanReceiveItem, TOO_LONG_DISTANCE_EXCHANGE_BUG_FIX)</summary>
    internal const int GIVE_MAX_DISTANCE = 2000;

    private readonly ILogger<ItemGiveHandler> _logger;

    public ItemGiveHandler(ILogger<ItemGiveHandler> logger)
    {
        _logger = logger;
    }

    public Task ExecuteAsync(GamePacketContext<ItemGive> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return Task.CompletedTask;
        }

        // The original also refuses while the player cannot handle items (CanHandleItem: own shop, refine,
        // cube, warping); none of those exist here yet. A dead player gives nothing.
        if (player.Dead)
        {
            _logger.LogDebug("Ignore item give from dead player {Name}", player.Name);
            return Task.CompletedTask;
        }

        // Only an NPC or monster of the player's own map (GetEntity looks there) and near him, like the original
        var entity = player.Map?.GetEntity(ctx.Packet.TargetVid);
        if (entity is null || entity.Type == EEntityType.PLAYER || entity.Map != player.Map ||
            player.DistanceTo(entity) > GIVE_MAX_DISTANCE)
        {
            _logger.LogDebug("Ignore item give to {Vid}: no NPC there or too far", ctx.Packet.TargetVid);
            return Task.CompletedTask;
        }

        // GetItem only looks in the player's own windows, at that slot; the count must be one he has
        var item = player.GetItem(ctx.Packet.Window, ctx.Packet.Position);
        if (item is null || ctx.Packet.Count == 0 || ctx.Packet.Count > item.Count ||
            (player is PlayerEntity timed && timed.IsHeld(item))) // expired (F2-05) or in the sash window (F2-04)
        {
            _logger.LogDebug("Ignore item give from {Window}:{Position} x{Count}", ctx.Packet.Window,
                ctx.Packet.Position, ctx.Packet.Count);
            return Task.CompletedTask;
        }

        // The blacksmith refines what is given to it (F2-03): its own window, not a dialog
        if (player is PlayerEntity smith && smith.Refinement.IsBlacksmith(entity.EntityClass))
        {
            smith.Refinement.OpenAtNpc(smith, entity, item);
            return Task.CompletedTask;
        }

        _logger.LogInformation("Item give to {Entity}", entity);
        // Not awaited, like ClickNpcHandler: the quest may answer with a dialog
        GameEventManager.RunWithoutWaiting(
            GameEventManager.OnNpcGiveAsync(entity.EntityClass, player, item, ctx.Packet.Count), _logger);
        return Task.CompletedTask;
    }
}
