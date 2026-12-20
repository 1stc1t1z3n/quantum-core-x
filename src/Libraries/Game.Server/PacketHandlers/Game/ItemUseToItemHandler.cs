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
/// One item used on another (CHARACTER::UseItem with a target cell). For now only metin stones on weapons and armour
/// (UseItemEx ITEM_METIN). Both items must be the player's own, in the inventory and not worn.
/// </summary>
internal class ItemUseToItemHandler(IItemManager itemManager) : IGamePacketHandler<ItemUseToItem>
{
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
            itemManager.GetItem(target.ItemId) is not { } targetProto)
        {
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

    // in the inventory, not worn (the original refuses an equipped target)
    private static bool InBag(PlayerEntity player, ItemInstance item) =>
        item.Window == WindowType.INVENTORY && item.Position < player.Inventory.Size;
}
