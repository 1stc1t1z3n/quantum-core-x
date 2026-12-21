using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.Game.PlayerUtils;

/// <summary>
/// Metin stones in the sockets of weapons and armour, with the original's rules (char_item.cpp, UseItemEx ITEM_METIN;
/// item.cpp, ModifyPoints). A socket holds 0 (none), 1 or 2 (open) or the vnum of the stone in it.
/// </summary>
internal static class MetinStones
{
    /// <summary>What a failed insert leaves in the socket (ITEM_BROKEN_METIN_VNUM)</summary>
    internal const uint BROKEN_STONE = 28960;

    internal const int SUCCESS_PERCENT = 30;

    private const EWearFlags ACCESSORIES = EWearFlags.BRACELET | EWearFlags.NECKLACE | EWearFlags.EARRINGS;

    /// <summary>
    /// Weapons and armour hold stones; the accessories do not (their sockets hold other values, the original skips
    /// them with IsAccessoryForSocket)
    /// </summary>
    public static bool TakesStones(ItemData? proto) => proto is not null &&
        (proto.IsType(EItemType.WEAPON) ||
         (proto.IsType(EItemType.ARMOR) && ((EWearFlags)proto.WearFlags & ACCESSORIES) == 0));

    /// <summary>The stone in a socket, or null (none, open, or not a stone)</summary>
    public static ItemData? Stone(IItemManager itemManager, int socket) =>
        socket > 2 && itemManager.GetItem((uint)socket) is { } proto && proto.IsType(EItemType.METIN) ? proto : null;

    /// <summary>
    /// The socket of <paramref name="target"/> that <paramref name="stone"/> goes in, or null with the reason
    /// for the player. Only these checks; the caller checks that both are in the inventory and not worn.
    /// </summary>
    public static int? FreeSocket(IItemManager itemManager, ItemData stone, ItemInstance target, ItemData targetProto,
        out string? refusal)
    {
        ArgumentNullException.ThrowIfNull(itemManager);
        ArgumentNullException.ThrowIfNull(stone);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(targetProto);
        var stoneWear = (EWearFlags)stone.WearFlags;
        if (targetProto.IsType(EItemType.ARMOR))
        {
            // only the body armour, and only stones made for it
            if ((stoneWear & EWearFlags.BODY) != EWearFlags.BODY ||
                ((EWearFlags)targetProto.WearFlags & EWearFlags.BODY) != EWearFlags.BODY)
            {
                refusal = "Esta pedra não pode ser colocada nesta armadura.";
                return null;
            }
        }
        else if (targetProto.IsType(EItemType.WEAPON))
        {
            if ((stoneWear & EWearFlags.WEAPON) != EWearFlags.WEAPON)
            {
                refusal = "Esta pedra não pode ser colocada numa arma.";
                return null;
            }
        }
        else
        {
            refusal = "Este item não tem ranhura para pedras.";
            return null;
        }

        // one stone of each kind (value 5) per item
        foreach (var socket in target.Sockets)
        {
            if (Stone(itemManager, socket) is { } inside && Value(inside, 5) == Value(stone, 5))
            {
                refusal = "Este item já tem uma pedra deste tipo.";
                return null;
            }
        }

        // the first open socket whose value is at least the stone's value 2
        for (var i = 0; i < target.Sockets.Length; i++)
        {
            var socket = target.Sockets[i];
            if (socket is >= 1 and <= 2 && socket >= Value(stone, 2))
            {
                refusal = null;
                return i;
            }
        }

        refusal = "Este item não tem nenhuma ranhura livre.";
        return null;
    }

    private static int Value(ItemData proto, int index) => index < proto.Values.Length ? proto.Values[index] : 0;
}
