using System.Globalization;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game;

namespace QuantumCore.Game.Commands;

/// <summary>The worn costumes, as the original's do_costume (taking them off is done in the client)</summary>
[Command("costume", "Shows the costumes you wear")]
[CommandNoPermission]
public class CostumeCommand : ICommandHandler
{
    private readonly IItemManager _itemManager;

    public CostumeCommand(IItemManager itemManager)
    {
        _itemManager = itemManager;
    }

    public Task ExecuteAsync(CommandContext ctx)
    {
        var equipment = ctx.Player.Inventory.EquipmentWindow;
        ctx.Player.SendChatInfo("COSTUME status:");
        Show(ctx, "BODY", equipment.Costume);
        Show(ctx, "HAIR", equipment.Hair);
        Show(ctx, "WEAPON", equipment.CostumeWeapon);
        return Task.CompletedTask;
    }

    private void Show(CommandContext ctx, string slot, ItemInstance? item)
    {
        if (item is null) return;
        var proto = _itemManager.GetItem(item.ItemId);
        var name = proto is null ? item.ItemId.ToString(CultureInfo.InvariantCulture) :
            proto.TranslatedName.Length > 0 ? proto.TranslatedName : proto.Name;
        ctx.Player.SendChatInfo($"  {slot}: {name}");
    }
}
