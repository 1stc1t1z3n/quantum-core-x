using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Extensions;
using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.Game.PlayerUtils;

/// <summary>
/// The sash (F2-04), with the original's rules (item.cpp, ModifyPoints and the SASH_* constants of item_length.h):
/// socket 0 is the absorption %, socket 1 the vnum of the absorbed weapon or body armour.
/// </summary>
internal static class Sash
{
    /// <summary>Our cap (the original goes to 25): an item above it, from the database or a bug, counts as this</summary>
    internal const int MAX_ABSORPTION = 20;

    internal const int ABSORPTION_SOCKET = 0, ABSORBED_SOCKET = 1;

    private const byte ARMOR_BODY = 0;

    public static bool IsSash(ItemData? proto) =>
        proto is not null && proto.IsType(EItemType.COSTUME) && proto.IsSubtype(EItemSubtype.COSTUME_SASH);

    /// <summary>
    /// The absorption %, capped. A sash still without one (socket 0 at 0, the original sets it when the item gets an
    /// owner) counts as its grade's (VALUE0): 1, 5, 10, and 11 for grade 4, the lowest of its 11-19 draw.
    /// </summary>
    public static int Absorption(ItemInstance sash, ItemData proto)
    {
        var socket = sash.Sockets[ABSORPTION_SOCKET];
        if (socket > 0) return Math.Min(socket, MAX_ABSORPTION);
        return proto.Values.ElementAtOrDefault(0) switch { 2 => 5, 3 => 10, 4 => 11, _ => 1 };
    }

    /// <summary>
    /// What a worn sash adds (CItem::ModifyPoints): a share of the absorbed item's base (attack and magic attack of
    /// a weapon, defence and magic defence of a body armour) and of its positive proto applies, and of the sash's
    /// own bonuses (copied from the absorbed item). The sash's own proto applies do not count.
    /// </summary>
    public static void AddBonuses(IItemManager itemManager, ItemInstance sash, ItemData proto, int[] bonus)
    {
        var percent = Absorption(sash, proto);
        if (itemManager.GetItem((uint)sash.Sockets[ABSORBED_SOCKET]) is { } absorbed)
        {
            var v = absorbed.Values;
            int V(int i) => v.ElementAtOrDefault(i);
            if (absorbed.IsType(EItemType.ARMOR) && absorbed.Subtype == ARMOR_BODY)
            {
                bonus[(byte)EApplyType.DEF_GRADE_BONUS] += Base(V(1) + V(5) * 2, percent, V(1) > 0 || V(5) > 0);
                bonus[(byte)EApplyType.MAGIC_DEF_GRADE] += Base(V(0), percent, V(0) > 0);
            }
            else if (absorbed.IsType(EItemType.WEAPON))
            {
                bonus[(byte)EApplyType.ATT_GRADE_BONUS] += Base(Math.Max(V(3), V(4)) + V(5), percent, V(3) > 0 || V(4) > 0);
                bonus[(byte)EApplyType.MAGIC_ATT_GRADE] += Base(Math.Max(V(1), V(2)) + V(5), percent, V(1) > 0 || V(2) > 0);
            }

            foreach (var apply in absorbed.Applies)
            {
                if (apply.Type == (byte)EApplyType.NONE || (int)apply.Value < 0) continue; // negatives do not pass
                bonus[apply.Type] += Share((int)apply.Value, percent);
            }
        }

        foreach (var attribute in sash.Attributes)
        {
            if (attribute.Type != 0) bonus[attribute.Type] += Share(attribute.Value, percent);
        }
    }

    /// <summary>value × percent, rounded half up (toward zero below it, as the original's cast); a positive value gives at least 1</summary>
    internal static int Share(int value, int percent)
    {
        var share = (int)(value * percent / 100.0 + .5);
        return value > 0 && share <= 0 ? share + 1 : share;
    }

    // the base values get 1 more whenever the absorbed item had them (the original adds it in both branches)
    private static int Base(int value, int percent, bool had) => (int)(value * percent / 100.0 + .5) + (had ? 1 : 0);
}
