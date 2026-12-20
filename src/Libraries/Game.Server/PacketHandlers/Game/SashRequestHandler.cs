using QuantumCore.API;
using QuantumCore.API.Packets.Sash;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>The sash window (F2-04): the rules live in <see cref="PlayerUtils.SashWindow"/></summary>
public class SashRequestHandler : IGamePacketHandler<SashRequest>
{
    public async Task ExecuteAsync(GamePacketContext<SashRequest> ctx, CancellationToken token = default)
    {
        if (ctx.Connection.Player is not PlayerEntity player)
        {
            ctx.Connection.Close();
            return;
        }

        var packet = ctx.Packet;
        switch (packet.Action)
        {
            case SashAction.Close:
                player.SashWindow.Close(player);
                break;
            case SashAction.Add:
                player.SashWindow.Add(player, packet.ItemWindow, packet.ItemCell, packet.Slot);
                break;
            case SashAction.Remove:
                player.SashWindow.Remove(player, packet.Slot);
                break;
            case SashAction.Refine:
                await player.SashWindow.RefineAsync(player);
                break;
        }
    }
}
