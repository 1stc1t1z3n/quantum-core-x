using System.Globalization;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using QuantumCore.API;

namespace QuantumCore.Game.PlayerUtils;

/// <summary>One material of a refine: <paramref name="Count"/> of the item <paramref name="Vnum"/></summary>
internal readonly record struct RefineMaterialCost(uint Vnum, uint Count);

/// <summary>What one refine set asks for: yang, materials and the chance in % that it works</summary>
internal sealed record RefineRow(uint Cost, int Probability, RefineMaterialCost[] Materials);

/// <summary>What a refine scroll does (the rules are in <see cref="Refine"/>)</summary>
public enum RefineScrollKind : byte
{
    None = 0,

    /// <summary>The chance of the table; a failure takes the item one level down (it stays if there is none)</summary>
    Blessing = 1,

    /// <summary>The chance of the table; a failure destroys the item</summary>
    Destroy = 2,

    /// <summary>A chance of its own, the same at every level (optionally only between two levels); a failure takes the item one level down</summary>
    Fixed = 3,

    /// <summary>A chance of its own for each level 0 to 8; a failure takes the item one level down</summary>
    Levels = 4,
}

/// <summary>One refine scroll of <c>refine_scrolls.txt</c>; <paramref name="Chances"/> is empty (the table's), one (fixed) or one per level</summary>
internal sealed record RefineScroll(RefineScrollKind Kind, int[] Chances, int MinLevel = 0, int MaxLevel = 9);

/// <summary>
/// The refine tables, read from the optional files <c>refine_proto.txt</c> and <c>refine_scrolls.txt</c> in the data
/// folder (the original keeps them in MySQL; see docs/design/melhoria-de-itens.md). Without the first no item can be
/// refined; without the second only the blacksmith works.
/// <list type="bullet">
/// <item><c>refine_proto.txt</c>: one refine set per line, by whitespace: <c>set cost prob [vnum count]...</c> with up
/// to 5 materials, the set being the <c>refine_set</c> of the item proto, <c>prob</c> 1 to 100.</item>
/// <item><c>refine_scrolls.txt</c>: one scroll per line: <c>vnum kind [numbers]</c> with the kind <c>blessing</c>,
/// <c>destroy</c>, <c>fixed chance [minLevel maxLevel]</c> or <c>levels c0 c1 ... c8</c> (nine chances).</item>
/// </list>
/// <c>#</c> starts a comment; a line that does not fit is skipped and logged; of a set or a scroll given twice the
/// last line counts.
/// </summary>
internal sealed class RefineTables(ILogger<RefineTables> logger, IFileProvider files) : ILoadable
{
    public const int MAX_MATERIALS = 5;

    /// <summary>No table: nothing can be refined (a player of a host without the files)</summary>
    internal static RefineTables Empty { get; } = new(Microsoft.Extensions.Logging.Abstractions.NullLogger<RefineTables>.Instance,
        new Microsoft.Extensions.FileProviders.NullFileProvider());

    public IReadOnlyDictionary<ushort, RefineRow> Rows { get; internal set; } = new Dictionary<ushort, RefineRow>();
    /// <summary>The NPCs that refine what is given to them: the blacksmiths of the Ulthar data: general, weapons, armour, accessories and the second general one</summary>
    public ISet<uint> Blacksmiths { get; } = new HashSet<uint> { 20016, 20044, 20045, 20046, 20091 };

    public IReadOnlyDictionary<uint, RefineScroll> Scrolls { get; internal set; } =
        new Dictionary<uint, RefineScroll>();

    public async Task LoadAsync(CancellationToken token = default)
    {
        if (await ReadAsync("refine_proto.txt", token) is { } rows)
        {
            Rows = ParseRows(rows, Skipped("refine_proto.txt"));
        }

        if (Rows.Count == 0)
        {
            logger.LogWarning("Item refining is OFF: refine_proto.txt is missing or has no valid row, so the " +
                              "blacksmith and the scrolls refuse every item (docs/design/melhoria-de-itens.md)");
        }

        if (await ReadAsync("refine_scrolls.txt", token) is { } scrolls)
        {
            Scrolls = ParseScrolls(scrolls, Skipped("refine_scrolls.txt"));
        }
    }

    private Action<int, string> Skipped(string name) => (line, text) =>
        logger.LogWarning("{File} line {Line} skipped, not a valid row: {Text}", name, line, text);

    private async Task<string?> ReadAsync(string name, CancellationToken token)
    {
        var file = files.GetFileInfo(name);
        if (!file.Exists)
        {
            logger.LogWarning("{Path} does not exist", file.PhysicalPath ?? name);
            return null;
        }

        await using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(token);
    }

    internal static Dictionary<ushort, RefineRow> ParseRows(string text, Action<int, string>? skipped = null)
    {
        var rows = new Dictionary<ushort, RefineRow>();
        foreach (var (number, cells, raw) in Lines(text))
        {
            if (cells.Length < 3 || cells.Length > 3 + MAX_MATERIALS * 2 || cells.Length % 2 == 0 ||
                !ushort.TryParse(cells[0], CultureInfo.InvariantCulture, out var set) ||
                !uint.TryParse(cells[1], CultureInfo.InvariantCulture, out var cost) || cost > int.MaxValue ||
                !int.TryParse(cells[2], CultureInfo.InvariantCulture, out var probability) ||
                probability is < 1 or > 100)
            {
                skipped?.Invoke(number, raw);
                continue;
            }

            List<RefineMaterialCost>? materials = [];
            for (var i = 3; i < cells.Length; i += 2)
            {
                if (!uint.TryParse(cells[i], CultureInfo.InvariantCulture, out var vnum) ||
                    !uint.TryParse(cells[i + 1], CultureInfo.InvariantCulture, out var count) || count == 0)
                {
                    materials = null;
                    break;
                }

                materials.Add(new RefineMaterialCost(vnum, count));
            }

            if (materials is null)
            {
                skipped?.Invoke(number, raw);
                continue;
            }

            rows[set] = new RefineRow(cost, probability, [.. materials]);
        }

        return rows;
    }

    internal static Dictionary<uint, RefineScroll> ParseScrolls(string text, Action<int, string>? skipped = null)
    {
        var scrolls = new Dictionary<uint, RefineScroll>();
        foreach (var (number, cells, raw) in Lines(text))
        {
            if (cells.Length < 2 || !uint.TryParse(cells[0], CultureInfo.InvariantCulture, out var vnum) ||
                ParseScroll(cells[1].ToLowerInvariant(), cells[2..]) is not { } scroll)
            {
                skipped?.Invoke(number, raw);
                continue;
            }

            scrolls[vnum] = scroll;
        }

        return scrolls;
    }

    private static RefineScroll? ParseScroll(string kind, string[] args)
    {
        var numbers = new List<int>();
        foreach (var arg in args)
        {
            if (!int.TryParse(arg, CultureInfo.InvariantCulture, out var n)) return null;
            numbers.Add(n);
        }

        static bool Chance(int n) => n is >= 1 and <= 100;
        switch (kind)
        {
            case "blessing" when numbers.Count == 0:
                return new RefineScroll(RefineScrollKind.Blessing, []);
            case "destroy" when numbers.Count == 0:
                return new RefineScroll(RefineScrollKind.Destroy, []);
            case "fixed" when numbers.Count is 1 or 3 && Chance(numbers[0]) &&
                              (numbers.Count == 1 || (numbers[1] >= 0 && numbers[2] >= numbers[1])):
                return numbers.Count == 1
                    ? new RefineScroll(RefineScrollKind.Fixed, [numbers[0]])
                    : new RefineScroll(RefineScrollKind.Fixed, [numbers[0]], numbers[1], numbers[2]);
            case "levels" when numbers.Count == 9 && numbers.All(Chance):
                return new RefineScroll(RefineScrollKind.Levels, [.. numbers]);
            default:
                return null;
        }
    }

    private static IEnumerable<(int Number, string[] Cells, string Raw)> Lines(string text)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Split('#')[0].Trim();
            if (line.Length == 0) continue;
            yield return (i + 1, line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), lines[i].Trim());
        }
    }
}
