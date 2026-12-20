using AwesomeAssertions;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.PlayerUtils;

namespace Game.Tests;

/// <summary>The design tables of PR #199: docs/design/dados/item_attr*.txt through the real Parse, and its design limits</summary>
public class ItemAttributeDesignTablesTests
{
    private static string Read(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "docs", "design", "dados"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, "docs", "design", "dados", name));
    }

    private static (List<ItemAttributeRow> Rows, List<string> Skipped) Load(string name)
    {
        var skipped = new List<string>();
        var rows = ItemAttributeTables.Parse(Read(name), (line, text) => skipped.Add($"{line}: {text}"));
        return (rows, skipped);
    }

    [Fact]
    public void Normal_AllRowsLoad()
    {
        var (rows, skipped) = Load("item_attr.txt");
        skipped.Should().BeEmpty();
        rows.Should().HaveCount(45);
    }

    [Fact]
    public void Rare_AllRowsLoad()
    {
        var (rows, skipped) = Load("item_attr_rare.txt");
        skipped.Should().BeEmpty();
        rows.Should().HaveCount(21);
    }

    // weapon body wrist foots neck head shield ear
    private static int SumAtMax(ItemAttributeRow r) =>
        r.MaxLevelBySet.Where(l => l > 0).Sum(l => r.Values[l - 1]);

    [Fact]
    public void DesignLimits()
    {
        var normal = Load("item_attr.txt").Rows;
        var rare = Load("item_attr_rare.txt").Rows;
        ItemAttributeRow N(EApplyType a) => normal.Single(r => r.Apply == (byte)a);

        // no class bonus or class resistance anywhere
        foreach (var r in normal.Concat(rare))
            ((EApplyType)r.Apply).ToString().Should().NotMatchRegex("WARRIOR|ASSASSIN|SURA|SHAMAN");

        // the element attack bonuses only as rares, only on the weapon
        foreach (var r in normal) r.Apply.Should().NotBeInRange((byte)EApplyType.ATTACK_BONUS_ELEC, (byte)EApplyType.ATTACK_BONUS_DARK);
        foreach (var r in rare.Where(r => r.Apply is >= (byte)EApplyType.ATTACK_BONUS_ELEC and <= (byte)EApplyType.ATTACK_BONUS_DARK))
            r.MaxLevelBySet.Skip(1).Should().AllBeEquivalentTo((byte)0);

        // the doc's sums: 30 % critical, 20 % penetrate, 30 % human (no cap in the code yet: BAL-15)
        SumAtMax(N(EApplyType.CRITICAL_PCT)).Should().Be(30);
        SumAtMax(N(EApplyType.PENETRATE_PCT)).Should().Be(20);
        SumAtMax(N(EApplyType.ATTACK_BONUS_HUMAN)).Should().BeLessThanOrEqualTo(30);

        // sash at 20 %: nothing absorbed from a weapon or body armour reaches half a level 5
        foreach (var r in normal.Where(r => r.MaxLevelBySet[0] > 0 || r.MaxLevelBySet[1] > 0))
        {
            var top = r.Values[Math.Max(r.MaxLevelBySet[0], r.MaxLevelBySet[1]) - 1];
            (top * 20 / 100).Should().BeLessThan(r.Values[4] / 2 + 1, ((EApplyType)r.Apply).ToString());
        }
    }
}
