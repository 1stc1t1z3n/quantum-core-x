using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.Game.PlayerUtils;

/// <summary>
/// One row of <c>item_attr</c> or <c>item_attr_rare</c>: how likely the bonus is, its value per level (1-5) and
/// the highest level per kind of item (<see cref="ItemBonuses.AttributeSet"/>; 0: never on that kind)
/// </summary>
internal sealed record ItemAttributeRow(byte Apply, int Probability, int[] Values, byte[] MaxLevelBySet);

/// <summary>
/// The random bonus tables, read from <c>item_attr.txt</c> and <c>item_attr_rare.txt</c> in the data folder (the
/// original keeps them in MySQL). One row per line, by whitespace: <c>apply prob lv1 lv2 lv3 lv4 lv5 weapon body
/// wrist foots neck head shield ear</c>, the apply by number (<c>apply+0</c> in the original's table) or by its
/// <see cref="EApplyType"/> name; <c>#</c> starts a comment and a first line starting with <c>apply</c> is a header.
/// A missing file leaves its table empty: no bonus can be added.
/// </summary>
internal sealed class ItemAttributeTables(ILogger<ItemAttributeTables> logger, IFileProvider files) : ILoadable
{
    public IReadOnlyList<ItemAttributeRow> Normal { get; internal set; } = [];
    public IReadOnlyList<ItemAttributeRow> Rare { get; internal set; } = [];

    public async Task LoadAsync(CancellationToken token = default)
    {
        Normal = await ReadAsync("item_attr.txt", token);
        Rare = await ReadAsync("item_attr_rare.txt", token);
    }

    private async Task<IReadOnlyList<ItemAttributeRow>> ReadAsync(string name, CancellationToken token)
    {
        var file = files.GetFileInfo(name);
        if (!file.Exists)
        {
            logger.LogWarning("{Path} does not exist, no random bonuses from it", file.PhysicalPath ?? name);
            return [];
        }

        await using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream);
        return Parse(await reader.ReadToEndAsync(token), (line, text) =>
            logger.LogWarning("{File} line {Line} skipped, not a bonus row: {Text}", name, line, text));
    }

    /// <summary>
    /// The rows of one table, by apply as the original (<c>ORDER BY apply</c>); bad lines are skipped, values must fit
    /// a bonus (16 bits), and of an apply given twice the last line counts (the original keeps one row per apply)
    /// </summary>
    internal static List<ItemAttributeRow> Parse(string text, Action<int, string>? skipped = null)
    {
        var rows = new List<ItemAttributeRow>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Split('#')[0].Trim();
            if (line.Length == 0 || (i == 0 && line.StartsWith("apply", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var cells = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (cells.Length != 15 || !Enum.TryParse<EApplyType>(cells[0], true, out var apply) ||
                apply == EApplyType.NONE || !int.TryParse(cells[1], out var probability) || probability < 0 ||
                !TryParseAll(cells[2..7], out short[] values) || !TryParseAll(cells[7..], out byte[] levels) ||
                levels.Any(x => x > ItemBonuses.MAX_LEVEL))
            {
                skipped?.Invoke(i + 1, lines[i].Trim());
                continue;
            }

            rows.RemoveAll(x => x.Apply == (byte)apply);
            rows.Add(new ItemAttributeRow((byte)apply, probability, [.. values.Select(x => (int)x)], levels));
        }

        return [.. rows.OrderBy(x => x.Apply)];
    }

    private static bool TryParseAll<T>(string[] cells, out T[] values) where T : IParsable<T>
    {
        values = new T[cells.Length];
        for (var i = 0; i < cells.Length; i++)
        {
            if (!T.TryParse(cells[i], null, out values[i]!))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Random bonuses as the original (item_attribute.cpp): up to 5 normal bonuses (slots 0-4) drawn from
/// <c>item_attr</c> by probability, never one the item already has (its proto included), and up to 2 rare ones
/// (slots 5-6) drawn evenly from <c>item_attr_rare</c> at level 5 (or the kind's highest). <c>roll(min, max)</c> is
/// inclusive, as the original's <c>number</c>. Works on a copy of the bonuses the caller then saves.
/// </summary>
internal static class ItemBonuses
{
    public const int NORMAL = 5, RARE = 2, MAX_LEVEL = 5;

    /// <summary>The chance (%) an add bonus item works, by the bonuses already there (aiItemAttributeAddPercent)</summary>
    public static readonly int[] AddPercent = [100, 80, 60, 50, 30];

    /// <summary>The chance (%) of each level, 1 to 5, of an added bonus (CItem::AddAttribute)</summary>
    public static readonly int[] AddLevels = [40, 50, 10, 0, 0];

    /// <summary>The chance (%) of each level of a changed bonus (CItem::ChangeAttribute)</summary>
    public static readonly int[] ChangeLevels = [0, 10, 40, 35, 15];

    /// <summary>The same for the change item 76014 (UseItemEx)</summary>
    public static readonly int[] ChangeLevels76014 = [0, 10, 50, 39, 1];

    // EArmorSubTypes: BODY, HEAD, SHIELD, WRIST, FOOTS, NECK, EAR -> ATTRIBUTE_SET_*: WEAPON, BODY, WRIST, FOOTS, NECK,
    // HEAD, SHIELD, EAR
    private static readonly int[] ArmourSets = [1, 5, 6, 2, 3, 4, 7];
    private const byte WEAPON_ARROW = 6, COSTUME_BODY = 0, COSTUME_HAIR = 1, COSTUME_WEAPON = 3;

    /// <summary>The kind of item for the tables (CItem::GetAttributeSetIndex); -1: no random bonuses</summary>
    public static int AttributeSet(ItemData proto) => (EItemType)proto.Type switch
    {
        EItemType.WEAPON => proto.Subtype == WEAPON_ARROW ? -1 : 0,
        EItemType.ARMOR => proto.Subtype < ArmourSets.Length ? ArmourSets[proto.Subtype] : -1,
        EItemType.COSTUME => proto.Subtype switch { COSTUME_BODY => 1, COSTUME_HAIR => 5, COSTUME_WEAPON => 0, _ => -1 },
        _ => -1,
    };

    /// <summary>Normal bonuses until the first empty slot (CItem::GetAttributeCount)</summary>
    public static int Count(ItemAttribute[] bonuses)
    {
        var i = 0;
        while (i < NORMAL && bonuses[i].Type != 0) i++;
        return i;
    }

    public static int RareCount(ItemAttribute[] bonuses) =>
        (bonuses[NORMAL].Type != 0 ? 1 : 0) + (bonuses[NORMAL + 1].Type != 0 ? 1 : 0);

    /// <summary>
    /// One more normal bonus (CItem::AddAttribute): the level by <see cref="AddLevels"/>, the bonus by
    /// <c>item_attr</c>. Nothing when the item has 5.
    /// </summary>
    public static void Add(IReadOnlyList<ItemAttributeRow> table, ItemData proto, ItemAttribute[] bonuses,
        Func<int, int, int> roll)
    {
        if (Count(bonuses) < NORMAL)
        {
            Put(table, proto, bonuses, AddLevels, roll);
        }
    }

    /// <summary>
    /// New normal bonuses, as many as there were (CItem::ChangeAttribute): all cleared, then each drawn again with
    /// <paramref name="levels"/>. Nothing when there were none.
    /// </summary>
    public static void Change(IReadOnlyList<ItemAttributeRow> table, ItemData proto, ItemAttribute[] bonuses,
        int[] levels, Func<int, int, int> roll)
    {
        var count = Count(bonuses);
        Array.Fill(bonuses, default, 0, NORMAL);
        for (var i = 0; i < count; i++)
        {
            Put(table, proto, bonuses, levels, roll);
        }
    }

    /// <summary>One more rare bonus (CItem::AddRareAttribute); false when there are 2 or none can go in</summary>
    public static bool AddRare(IReadOnlyList<ItemAttributeRow> table, ItemData proto, ItemAttribute[] bonuses,
        Func<int, int, int> roll)
    {
        var count = RareCount(bonuses);
        var set = AttributeSet(proto);
        if (count >= RARE || set < 0)
        {
            return false;
        }

        var available = table.Where(r => r.MaxLevelBySet[set] > 0 &&
                                         !bonuses[NORMAL..].Any(b => b.Type == r.Apply)).ToArray();
        if (available.Length == 0)
        {
            return false; // the original indexes an empty list here
        }

        var row = available[roll(0, available.Length - 1)];
        var level = Math.Min(MAX_LEVEL, (int)row.MaxLevelBySet[set]);
        bonuses[NORMAL + count] = new ItemAttribute(row.Apply, (short)row.Values[level - 1]);
        return true;
    }

    /// <summary>
    /// The rare bonuses drawn again, as many as there were (CItem::ChangeRareAttribute); false if none, or if no rare
    /// row fits the kind of item (the original would clear them first and then index an empty list)
    /// </summary>
    public static bool ChangeRare(IReadOnlyList<ItemAttributeRow> table, ItemData proto, ItemAttribute[] bonuses,
        Func<int, int, int> roll)
    {
        var count = RareCount(bonuses);
        var set = AttributeSet(proto);
        if (count == 0 || set < 0 || !table.Any(r => r.MaxLevelBySet[set] > 0))
        {
            return false;
        }

        Array.Fill(bonuses, default, NORMAL, count);
        for (var i = 0; i < count; i++)
        {
            AddRare(table, proto, bonuses, roll);
        }

        return true;
    }

    // CItem::PutAttribute: the level by the table (a table short of 100 % can give level 6, which puts nothing),
    // then PutAttributeWithLevel
    private static void Put(IReadOnlyList<ItemAttributeRow> table, ItemData proto, ItemAttribute[] bonuses,
        int[] levels, Func<int, int, int> roll)
    {
        var percent = roll(1, 100);
        var level = 0;
        while (level < MAX_LEVEL && percent > levels[level])
        {
            percent -= levels[level++];
        }

        level++;
        var set = AttributeSet(proto);
        if (set < 0 || level > MAX_LEVEL)
        {
            return;
        }

        var available = table.Where(r => r.MaxLevelBySet[set] > 0 && !Has(proto, bonuses, r.Apply)).ToArray();
        var total = available.Sum(r => r.Probability);
        if (total <= 0)
        {
            return;
        }

        var draw = roll(1, total);
        var row = available.First(r => (draw -= r.Probability) <= 0);
        level = Math.Min(level, row.MaxLevelBySet[set]);
        var value = row.Values[Math.Min(MAX_LEVEL, level) - 1];
        if (value != 0)
        {
            bonuses[Count(bonuses)] = new ItemAttribute(row.Apply, (short)value);
        }
    }

    // CItem::HasAttr: the proto's applies and the normal bonuses (not the rare ones)
    private static bool Has(ItemData proto, ItemAttribute[] bonuses, byte apply) =>
        proto.Applies.Any(a => a.Type == apply) || bonuses[..NORMAL].Any(b => b.Type == apply);
}
