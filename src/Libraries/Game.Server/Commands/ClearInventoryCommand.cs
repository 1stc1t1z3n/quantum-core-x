using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game;

namespace QuantumCore.Game.Commands;

[Command("ip", "Clears inventory and equipped items")]
[Command("ipurge", "Clears inventory and equipped items")]
public class ClearInventoryCommand : ICommandHandler
{
    public async Task ExecuteAsync(CommandContext ctx)
    {
        var items = ctx.Player.Inventory.Items
            .Append(ctx.Player.Inventory.EquipmentWindow.Body)
            .Append(ctx.Player.Inventory.EquipmentWindow.Bracelet)
            .Append(ctx.Player.Inventory.EquipmentWindow.Costume)
            .Append(ctx.Player.Inventory.EquipmentWindow.CostumeWeapon)
            .Append(ctx.Player.Inventory.EquipmentWindow.Earrings)
            .Append(ctx.Player.Inventory.EquipmentWindow.Hair)
            .Append(ctx.Player.Inventory.EquipmentWindow.Head)
            .Append(ctx.Player.Inventory.EquipmentWindow.Necklace)
            .Append(ctx.Player.Inventory.EquipmentWindow.Shoes)
            .Append(ctx.Player.Inventory.EquipmentWindow.Weapon)
            .Where(x => x is not null)
            .Cast<ItemInstance>()
            .ToArray();
        foreach (var item in items)
        {
            await ctx.Player.DestroyItemAsync(item); // the row first: a refused one stays, in memory too
        }

        ctx.Player.SendInventory();
    }
}