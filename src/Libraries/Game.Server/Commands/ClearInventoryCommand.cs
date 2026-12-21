using QuantumCore.API;
using QuantumCore.Game.World.Entities;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game;
using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.Game.Commands;

[Command("ip", "Clears inventory and equipped items")]
[Command("ipurge", "Clears inventory and equipped items")]
public class ClearInventoryCommand : ICommandHandler
{
    public async Task ExecuteAsync(CommandContext ctx)
    {
        // every worn slot, not a hand-made list (it had left the shield out)
        var items = ctx.Player.Inventory.Items
            .Concat(Enum.GetValues<EquipmentSlot>().Select(ctx.Player.Inventory.EquipmentWindow.GetItem))
            .OfType<ItemInstance>()
            .ToArray();
        foreach (var item in items)
        {
            if (ctx.Player is PlayerEntity { } owner && owner.IsHeld(item)) continue; // expired, in a window or being written
            await ctx.Player.DestroyItemAsync(item); // the row first: a refused one stays, in memory too
        }

        ctx.Player.SendInventory();
    }
}