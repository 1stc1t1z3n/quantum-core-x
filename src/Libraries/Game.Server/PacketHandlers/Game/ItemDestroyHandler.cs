using QuantumCore.API;
using QuantumCore.API.PluginTypes;
using QuantumCore.API.Packets;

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

        // The row first: if the database refuses (dead letter), the item never left the inventory or the client
        await player.DestroyItemAsync(item);
    }
}
