using AwesomeAssertions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.Game.PlayerUtils;
using Xunit;

namespace Game.Tests;

/// <summary>The optional refine files (docs/design/melhoria-de-itens.md), with invented rows</summary>
public class RefineTablesTests
{
    [Fact]
    public void ParseRows_ReadsSetCostChanceAndMaterials()
    {
        var skipped = new List<int>();
        var rows = RefineTables.ParseRows("""
            # set cost prob  vnum count ...
            7  10000  60  9001 3  9002 1
            8  0      100
            9  5      0   9001 1          # chance 0 is not valid
            10 5      50  9001            # a material without count
            11 5      50  9001 0          # a count of 0
            12 5      50  1 1 2 1 3 1 4 1 5 1 6 1
            7  20000  70  9001 4          # the last line of a set counts
            x  1      1
            """, (line, _) => skipped.Add(line));

        rows.Keys.Should().BeEquivalentTo(new ushort[] { 7, 8 });
        rows[7].Should().BeEquivalentTo(new RefineRow(20000, 70, [new(9001, 4)]));
        rows[8].Materials.Should().BeEmpty();
        skipped.Should().Equal(4, 5, 6, 7, 9);
    }

    [Fact]
    public void ParseScrolls_ByKindName_SkipsTheRest()
    {
        var skipped = new List<int>();
        var scrolls = RefineTables.ParseScrolls("9100 blessing\n9101 SAFE\n9102 hyuniron\n9103\n9104 7\n",
            (line, _) => skipped.Add(line));

        scrolls.Should().BeEquivalentTo(new Dictionary<uint, RefineScrollKind>
        {
            [9100] = RefineScrollKind.Blessing, [9101] = RefineScrollKind.Safe,
        });
        skipped.Should().Equal(3, 4, 5);
    }

    [Fact]
    public async Task Load_MissingFiles_LeavesTheTablesEmpty()
    {
        var tables = new RefineTables(NullLogger<RefineTables>.Instance, new NullFileProvider());

        await tables.LoadAsync(TestContext.Current.CancellationToken);

        (tables.Rows, tables.Scrolls).Should().BeEquivalentTo((new Dictionary<ushort, RefineRow>(),
            new Dictionary<uint, RefineScrollKind>()));
    }
}
