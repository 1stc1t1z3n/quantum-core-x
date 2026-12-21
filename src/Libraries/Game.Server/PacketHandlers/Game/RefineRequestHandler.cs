using QuantumCore.API;
using QuantumCore.API.Packets.Refine;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>The answer to the refine window (CG REFINE): the rules live in <see cref="PlayerUtils.ItemRefinement"/></summary>
public class RefineRequestHandler : IGamePacketHandler<RefineRequest>
{
    public async Task ExecuteAsync(GamePacketContext<RefineRequest> ctx, CancellationToken token = default)
    {
        if (ctx.Connection.Player is not PlayerEntity player)
        {
            ctx.Connection.Close();
            return;
        }

        await player.Refinement.ConfirmAsync(player, ctx.Packet.Position, ctx.Packet.Type);
    }
}
