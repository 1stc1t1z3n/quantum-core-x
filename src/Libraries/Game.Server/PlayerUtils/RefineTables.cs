using System.Globalization;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using QuantumCore.API;

namespace QuantumCore.Game.PlayerUtils;

/// <summary>One material of a refine: <paramref name="Count"/> of the item <paramref name="Vnum"/></summary>
internal readonly record struct RefineMaterialCost(uint Vnum, uint Count);

/// <summary>What one refine set asks for: yang, materials and the chance in % that it works</summary>
internal sealed record RefineRow(uint Cost, int Probability, RefineMaterialCost[] Materials);

/// <summary>What a refine scroll changes (the number is the type the client is told)</summary>
public enum RefineScrollKind : byte
{
    None = 0,

    /// <summary>A failure takes the item one level down instead of destroying it</summary>
    Blessing = 2,

    /// <summary>A failure leaves the item as it was (the client asks no confirmation for this type)</summary>
    Safe = 5,
}

/// <summary>
/// The refine tables, read from the optional files <c>refine_proto.txt</c> and <c>refine_scrolls.txt</c> in the data
/// folder (the original keeps them in MySQL; see docs/design/melhoria-de-itens.md). Without the first no item can be
/// refined; without the second only the blacksmith works.
/// <list type="bullet">
/// <item><c>refine_proto.txt</c>: one refine set per line, by whitespace: <c>set cost prob [vnum count]...</c> with up
/// to 5 materials, the set being the <c>refine_set</c> of the item proto, <c>prob</c> 1 to 100.</item>
/// <item><c>refine_scrolls.txt</c>: one scroll per line: <c>vnum kind</c>, the kind <c>blessing</c> or <c>safe</c>.</item>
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
    /// <summary>The NPCs that refine what is given to them: the blacksmith of the Ulthar data and its weapon and armour smiths</summary>
    public ISet<uint> Blacksmiths { get; } = new HashSet<uint> { 20016, 20044, 20045 };

    public IReadOnlyDictionary<uint, RefineScrollKind> Scrolls { get; internal set; } =
        new Dictionary<uint, RefineScrollKind>();

    public async Task LoadAsync(CancellationToken token = default)
    {
        if (await ReadAsync("refine_proto.txt", token) is { } rows)
        {
            Rows = ParseRows(rows, Skipped("refine_proto.txt"));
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
            logger.LogWarning("{Path} does not exist, nothing to refine from it", file.PhysicalPath ?? name);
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
                !uint.TryParse(cells[1], CultureInfo.InvariantCulture, out var cost) ||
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

    internal static Dictionary<uint, RefineScrollKind> ParseScrolls(string text, Action<int, string>? skipped = null)
    {
        var scrolls = new Dictionary<uint, RefineScrollKind>();
        foreach (var (number, cells, raw) in Lines(text))
        {
            if (cells.Length != 2 || !uint.TryParse(cells[0], CultureInfo.InvariantCulture, out var vnum) ||
                !Enum.TryParse<RefineScrollKind>(cells[1], true, out var kind) ||
                !Enum.IsDefined(kind) || kind == RefineScrollKind.None)
            {
                skipped?.Invoke(number, raw);
                continue;
            }

            scrolls[vnum] = kind;
        }

        return scrolls;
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
