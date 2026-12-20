using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.Game.World.Entities;

namespace QuantumCore.Game;

/// <summary>
/// The original's text tags in the chat and the whispers (input_main.cpp, ProcessTextTag), for everyone (GMs too):
/// colour (|c) without an item link (|H) is refused, and each link uses up a prism (71113), the message refused
/// without enough of them. The link itself is not checked, as in the original. Not here: the original refuses a link
/// while trading and keeps the prisms on sale in the player's shop, neither of which this server has yet.
/// </summary>
internal static class ChatTags
{
    public const uint Prism = 71113;

    /// <summary>The links and whether there is colour, read as the original's GetTextTag: "||" is an escaped bar</summary>
    public static (int Links, bool Colored) Scan(ReadOnlySpan<char> text)
    {
        var links = 0;
        var colored = false;
        var i = text.IndexOf('|');
        if (i < 0) return (0, false); // no tags: nothing more to read

        while (i < text.Length)
        {
            if (text[i] != '|' || i + 1 >= text.Length)
            {
                i++;
                continue;
            }

            switch (text[i + 1])
            {
                case 'H':
                    links++;
                    break;
                case 'c':
                    colored = true;
                    break;
                case '|' or 'h':
                    break;
                default:
                    i++; // a bar alone
                    continue;
            }

            i += 2;
        }

        return (links, colored);
    }

    /// <summary>
    /// True when the text may be sent: no colour without a link, and its links paid in prisms, used up (and written)
    /// before it is sent; prisms that expired or are in the sash window do not count. False, with nothing used up,
    /// when it is refused; the caller tells the player.
    /// </summary>
    public static async Task<bool> PayAsync(PlayerEntity player, string text)
    {
        var (links, colored) = Scan(text);
        if (links == 0) return !colored;

        var prisms = player.Inventory.Items.Where(x => x.ItemId == Prism && !player.IsHeld(x)).ToList();
        if (prisms.Sum(x => x.Count) < links) return false;

        // from the stacks in order, as the original's RemoveSpecifyItem; all of them in one write unit
        var uses = new List<(ItemInstance, byte)>();
        var left = links;
        foreach (var stack in prisms)
        {
            var take = (byte)Math.Min(left, stack.Count);
            uses.Add((stack, take));
            left -= take;
            if (left == 0) break;
        }

        await player.UseAsync(uses);
        return true;
    }

    /// <summary>The original's "%s needed.", in Portuguese</summary>
    public static string Needed(IItemManager items)
    {
        var proto = items.GetItem(Prism);
        var name = proto is null ? "Vidro da Perspicácia" : proto.TranslatedName.Length > 0 ? proto.TranslatedName : proto.Name;
        return $"Precisas de {name}.";
    }
}
