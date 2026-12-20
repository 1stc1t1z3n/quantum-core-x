using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

public class ItemDestroyHandler : IGamePacketHandler<ItemDestroy>
{
    public async Task ExecuteAsync(GamePacketContext<ItemDestroy> ctx, CancellationToken token = default)
    {
        var player = ctx.Connection.Player;
        if (player is null)
        {
            ctx.Connection.Close();
            return;
        }

        var item = player.GetItem(ctx.Packet.Window, ctx.Packet.Position);
        if (item is null)
        {
            return;
        }

        if (player is PlayerEntity worn && !worn.CanUnequip(item))
        {
            return; // the weapon stays on under a weapon costume (F2-05)
        }

        // The row first: if the database refuses (dead letter), the item never left the inventory or the client
        await player.DestroyItemAsync(item);
    }
}
