using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Packets;
using QuantumCore.API.PluginTypes;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game.PacketHandlers.Game;

/// <summary>
/// One item used on another (CHARACTER::UseItem with a target cell): metin stones on weapons and armour (UseItemEx
/// ITEM_METIN) and the items that add or change bonuses (USE_ADD_ATTRIBUTE, USE_ADD_ATTRIBUTE2,
/// USE_CHANGE_ATTRIBUTE, and 71051/71052 for the rare ones). Both items must be the player's own, in the inventory
/// and not worn. A refused use keeps the item; a failed roll uses it up.
/// </summary>
internal class ItemUseToItemHandler(IItemManager itemManager, ItemAttributeTables tables)
    : IGamePacketHandler<ItemUseToItem>
{
    // EUseSubTypes
    private const byte USE_SPECIAL = 10, USE_CHANGE_ATTRIBUTE = 18, USE_ADD_ATTRIBUTE = 19, USE_ADD_ATTRIBUTE2 = 22;
    private const uint ADD_RARE = 71051, CHANGE_RARE = 71052, CHANGE_76014 = 76014;

    // the green ones (the original hard-codes them): only weapons and body armour up to level 40
    private static readonly uint[] UpToLevel40 = [71151, 76023, 71152, 76024];

    public async Task ExecuteAsync(GamePacketContext<ItemUseToItem> ctx, CancellationToken token = default)
    {
        if (ctx.Connection.Player is not PlayerEntity player)
        {
            ctx.Connection.Close();
            return;
        }

        var packet = ctx.Packet;
        if (packet.SourceWindow != WindowType.INVENTORY || packet.TargetWindow != WindowType.INVENTORY ||
            player.GetItem(packet.SourceWindow, packet.SourcePosition) is not { } source ||
            player.GetItem(packet.TargetWindow, packet.TargetPosition) is not { } target ||
            ReferenceEquals(source, target) || !InBag(player, source) || !InBag(player, target) ||
            itemManager.GetItem(source.ItemId) is not { } sourceProto ||
            itemManager.GetItem(target.ItemId) is not { } targetProto ||
            player.IsHeld(source) || player.IsHeld(target)) // expired (F2-05) or in the sash window (F2-04)
        {
            return;
        }

        if (sourceProto.IsType(EItemType.USE))
        {
            await UseBonusItemAsync(player, source, sourceProto, target, targetProto);
            return;
        }

        if (!sourceProto.IsType(EItemType.METIN))
        {
            return;
        }

        if (MetinStones.FreeSocket(itemManager, sourceProto, target, targetProto, out var refusal) is not { } socket)
        {
            player.SendChatInfo(refusal!);
            return;
        }

        player.SendChatInfo(await player.InsertStoneAsync(source, target, socket)
            ? "The stone was put in the socket."
            : "The stone broke.");
    }

    private async Task UseBonusItemAsync(PlayerEntity player, ItemInstance item, ItemData proto,
        ItemInstance target, ItemData targetProto)
    {
        var bonuses = (ItemAttribute[])target.Attributes.Clone();
        var rare = proto.Subtype == USE_SPECIAL && item.ItemId is ADD_RARE or CHANGE_RARE;
        if (!rare && proto.Subtype is not (USE_CHANGE_ATTRIBUTE or USE_ADD_ATTRIBUTE or USE_ADD_ATTRIBUTE2))
        {
            return;
        }

        if (targetProto.IsType(EItemType.COSTUME) || ItemBonuses.AttributeSet(targetProto) < 0)
        {
            player.SendChatInfo("The bonuses of this item cannot be changed.");
            return;
        }

        if (UpToLevel40.Contains(item.ItemId) && !UpToLevel40Target(targetProto))
        {
            player.SendChatInfo("This item only works on weapons and body armour up to level 40.");
            return;
        }

        string message;
        var count = ItemBonuses.Count(bonuses);
        switch (rare ? item.ItemId : proto.Subtype)
        {
            case ADD_RARE:
                if (!ItemBonuses.AddRare(tables.Rare, targetProto, bonuses, player.RollInclusive))
                {
                    player.SendChatInfo("No more rare bonuses can be added to this item.");
                    return;
                }

                message = "A rare bonus was added.";
                break;
            case CHANGE_RARE:
                if (!ItemBonuses.ChangeRare(tables.Rare, targetProto, bonuses, player.RollInclusive))
                {
                    player.SendChatInfo("This item has no rare bonus to change.");
                    return;
                }

                message = "The rare bonuses were changed.";
                break;
            case USE_CHANGE_ATTRIBUTE:
                if (count == 0)
                {
                    player.SendChatInfo("This item has no bonus to change.");
                    return;
                }

                ItemBonuses.Change(tables.Normal, targetProto, bonuses,
                    item.ItemId == CHANGE_76014 ? ItemBonuses.ChangeLevels76014 : ItemBonuses.ChangeLevels,
                    player.RollInclusive);
                message = "The bonuses were changed.";
                break;
            case USE_ADD_ATTRIBUTE when count >= 4:
                player.SendChatInfo("No more bonuses can be added with this item.");
                return;
            case USE_ADD_ATTRIBUTE2 when count != 4:
                player.SendChatInfo(count < 4
                    ? "Add bonuses with the other item first."
                    : "No more bonuses can be added with this item.");
                return;
            default: // add, add2: the chance falls with the bonuses already there
                if (player.RollInclusive(1, 100) <= ItemBonuses.AddPercent[count])
                {
                    ItemBonuses.Add(tables.Normal, targetProto, bonuses, player.RollInclusive);
                    message = "A bonus was added.";
                }
                else
                {
                    bonuses = target.Attributes; // used up, nothing added
                    message = "Adding the bonus failed.";
                }

                break;
        }

        await player.UseOneOnAsync(item, target, target.Sockets, bonuses);
        player.SendChatInfo(message);
    }

    private static bool UpToLevel40Target(ItemData proto) =>
        (proto.IsType(EItemType.WEAPON) || (proto.IsType(EItemType.ARMOR) && proto.Subtype == 0)) &&
        !proto.Limits.Any(l => l.Type == (byte)ELimitType.LEVEL && l.Value > 40);

    // in the inventory, not worn (the original refuses an equipped target)
    private static bool InBag(PlayerEntity player, ItemInstance item) =>
        item.Window == WindowType.INVENTORY && item.Position < player.Inventory.Size;
}
