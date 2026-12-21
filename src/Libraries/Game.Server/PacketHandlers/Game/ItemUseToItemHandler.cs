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
/// USE_CHANGE_ATTRIBUTE, and 71051/71052 for the rare ones), and the sash cleaning scroll (F2-24). Both items must be
/// the player's own, in the inventory and not worn, nor held (expired, or in the sash window). A refused use keeps the
/// item; a failed roll uses it up.
/// </summary>
internal class ItemUseToItemHandler(IItemManager itemManager, ItemAttributeTables tables,
    RefineTables? refine = null)
    : IGamePacketHandler<ItemUseToItem>
{
    // EUseSubTypes
    private const byte USE_SPECIAL = 10, USE_DETACHMENT = 14, USE_CHANGE_ATTRIBUTE = 18, USE_ADD_ATTRIBUTE = 19,
        USE_ADD_ATTRIBUTE2 = 22;

    private const int SASH_CLEAN = 7; // the original's SASH_CLEAN_ATTR_VALUE0: a detachment with VALUE0 7 (85009)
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

        if (refine?.Scrolls.ContainsKey(source.ItemId) == true) // a refine scroll (F2-03): the window, then the confirmation
        {
            player.Refinement.OpenWithScroll(player, source, target);
            return;
        }

        if (sourceProto.IsType(EItemType.USE) && sourceProto.Subtype == USE_DETACHMENT &&
            sourceProto.Values.ElementAtOrDefault(0) == SASH_CLEAN)
        {
            await CleanSashAsync(player, source, target, targetProto);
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
            ? "A pedra foi colocada na ranhura."
            : "A pedra partiu-se.");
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
            player.SendChatInfo("Os bónus deste item não podem ser alterados.");
            return;
        }

        if (UpToLevel40.Contains(item.ItemId) && !UpToLevel40Target(targetProto))
        {
            player.SendChatInfo("Este item só funciona em armas e armaduras até ao nível 40.");
            return;
        }

        string message;
        var count = ItemBonuses.Count(bonuses);
        switch (rare ? item.ItemId : proto.Subtype)
        {
            case ADD_RARE:
                if (!ItemBonuses.AddRare(tables.Rare, targetProto, bonuses, player.RollInclusive))
                {
                    player.SendChatInfo("Já não se podem juntar mais bónus raros a este item.");
                    return;
                }

                message = "A rare bonus was added.";
                break;
            case CHANGE_RARE:
                if (!ItemBonuses.ChangeRare(tables.Rare, targetProto, bonuses, player.RollInclusive))
                {
                    player.SendChatInfo("Este item não tem nenhum bónus raro para mudar.");
                    return;
                }

                message = "The rare bonuses were changed.";
                break;
            case USE_CHANGE_ATTRIBUTE:
                if (count == 0)
                {
                    player.SendChatInfo("Este item não tem nenhum bónus para mudar.");
                    return;
                }

                ItemBonuses.Change(tables.Normal, targetProto, bonuses,
                    item.ItemId == CHANGE_76014 ? ItemBonuses.ChangeLevels76014 : ItemBonuses.ChangeLevels,
                    player.RollInclusive);
                message = "The bonuses were changed.";
                break;
            case USE_ADD_ATTRIBUTE when count >= 4:
                player.SendChatInfo("Já não se podem juntar mais bónus com este item.");
                return;
            case USE_ADD_ATTRIBUTE2 when count != 4:
                player.SendChatInfo(count < 4
                    ? "Junta primeiro bónus com o outro item."
                    : "Já não se podem juntar mais bónus com este item.");
                return;
            default: // add, add2: the chance falls with the bonuses already there
                if (player.RollInclusive(1, 100) <= ItemBonuses.AddPercent[count])
                {
                    ItemBonuses.Add(tables.Normal, targetProto, bonuses, player.RollInclusive);
                    message = "Foi juntado um bónus.";
                }
                else
                {
                    bonuses = target.Attributes; // used up, nothing added
                    message = "Não foi possível juntar o bónus.";
                }

                break;
        }

        await player.UseOneOnAsync(item, target, target.Sockets, bonuses);
        player.SendChatInfo(message);
    }

    /// <summary>
    /// The cleaning scroll (CHARACTER::CleanSashAttr): the sash forgets the absorbed item and its 7 bonuses, and keeps
    /// its grade (the vnum) and its absorption %; one scroll is used up, in the same unit as the sash. Only a sash
    /// (costume type and sash subtype: the original checks either, and cleaned a bow, subtype 2 too) that absorbed
    /// something.
    /// </summary>
    private static async Task CleanSashAsync(PlayerEntity player, ItemInstance scroll, ItemInstance sash,
        ItemData sashProto)
    {
        if (!Sash.IsSash(sashProto))
        {
            player.SendChatInfo("Este pergaminho só limpa faixas.");
            return;
        }

        if (sash.Sockets[Sash.ABSORBED_SOCKET] <= 0)
        {
            player.SendChatInfo("Esta faixa não absorveu nenhum item.");
            return;
        }

        var sockets = (int[])sash.Sockets.Clone();
        sockets[Sash.ABSORBED_SOCKET] = 0;
        await player.UseOneOnAsync(scroll, sash, sockets, new ItemAttribute[ItemInstance.ATTRIBUTE_COUNT]);
        player.SendChatInfo("A faixa foi limpa: pode absorver outro item.");
    }

    private static bool UpToLevel40Target(ItemData proto) =>
        (proto.IsType(EItemType.WEAPON) || (proto.IsType(EItemType.ARMOR) && proto.Subtype == 0)) &&
        !proto.Limits.Any(l => l.Type == (byte)ELimitType.LEVEL && l.Value > 40);

    // in the inventory, not worn (the original refuses an equipped target)
    private static bool InBag(PlayerEntity player, ItemInstance item) =>
        item.Window == WindowType.INVENTORY && item.Position < player.Inventory.Size;
}
