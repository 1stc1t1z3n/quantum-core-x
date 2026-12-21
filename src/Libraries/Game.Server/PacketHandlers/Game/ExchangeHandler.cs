using QuantumCore.API;
using QuantumCore.API.Packets.Exchange;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>
/// The trade window (docs/design/trades.md). The packet only names things: a player, a cell, a slot, an amount. Each
/// is checked against the real state in <see cref="Trade"/>; anything that does not make sense (no trade, a
/// subheader we do not have, a value out of range) is ignored, as the original does.
/// </summary>
public class ExchangeHandler : IGamePacketHandler<ExchangeRequest>
{
    public Task ExecuteAsync(GamePacketContext<ExchangeRequest> ctx, CancellationToken token = default)
    {
        if (ctx.Connection.Player is not PlayerEntity player)
        {
            ctx.Connection.Close();
            return Task.CompletedTask;
        }

        var packet = ctx.Packet;
        if (packet.Action == ExchangeAction.Start)
        {
            // another player of this map; an NPC, a monster or an unknown VID is nobody to trade with
            if (player.Trade is null && player.Map?.GetEntity(packet.Arg1) is PlayerEntity other)
            {
                Trade.Start(player, other);
            }

            return Task.CompletedTask;
        }

        if (player.Trade is not { } trade)
        {
            return Task.CompletedTask;
        }

        switch (packet.Action)
        {
            case ExchangeAction.ItemAdd:
                trade.Add(player, packet.Window, packet.Cell, packet.Slot);
                break;
            case ExchangeAction.ItemDel:
                trade.Remove(player, packet.Arg1);
                break;
            case ExchangeAction.GoldAdd:
                trade.SetGold(player, packet.Arg1);
                break;
            case ExchangeAction.Accept:
                trade.Accept(player);
                break;
            case ExchangeAction.Cancel:
                trade.CancelBy(player);
                break;
        }

        return Task.CompletedTask;
    }
}
