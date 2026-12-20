using AwesomeAssertions;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.PlayerUtils;

namespace Game.Tests;

/// <summary>
/// F2-17: the random bonuses as the original's item_attribute.cpp, by hand: the kind of item, the level tables, the
/// draw by probability, no bonus twice, the highest level per kind, 5 normal and 2 rare at most
/// </summary>
public class ItemBonusTests
{
    private const byte CRITICAL = (byte)EApplyType.CRITICAL_PCT, PENETRATE = (byte)EApplyType.PENETRATE_PCT;
    private const byte MAX_HP = (byte)EApplyType.MAX_HP;

    // by apply: max HP (prob 60, not on weapons), critical (prob 10, weapons up to level 5, body armour up to 2),
    // penetration (prob 30, weapons only, up to 3). A weapon draws out of 40: 1-10 critical, 11-40 penetration.
    private static readonly List<ItemAttributeRow> Table = ItemAttributeTables.Parse(string.Join('\n',
        "# apply prob lv1 lv2 lv3 lv4 lv5 weapon body wrist foots neck head shield ear",
        "PENETRATE_PCT 30 1 2 3 4 5 3 0 0 0 0 0 0 0",
        "15 10 1 2 3 5 10 5 2 0 0 0 0 0 0",
        "MAX_HP 60 100 200 300 400 500 0 5 5 5 5 5 5 5"));

    private static readonly ItemData Sword = new() { Type = (byte)EItemType.WEAPON };
    private static readonly ItemData Body = new() { Type = (byte)EItemType.ARMOR, Subtype = 0 };

    // the rolls in order, each checked inside its range
    private static Func<int, int, int> Rolls(params int[] rolls)
    {
        var queue = new Queue<int>(rolls);
        return (min, max) =>
        {
            var roll = queue.Dequeue();
            roll.Should().BeInRange(min, max);
            return roll;
        };
    }

    private static ItemAttribute[] Bonuses(params ItemAttribute[] first)
    {
        var bonuses = new ItemAttribute[ItemInstance.ATTRIBUTE_COUNT];
        first.CopyTo(bonuses, 0);
        return bonuses;
    }

    [Fact]
    public void Parse_SortedByApply_NamesOrNumbers_BadLinesSkipped()
    {
        var skipped = new List<int>();
        var rows = ItemAttributeTables.Parse(
            "apply prob lv1 lv2 lv3 lv4 lv5 weapon body wrist foots neck head shield ear\n" +
            "MAX_HP 60 100 200 300 400 500 0 5 5 5 5 5 5 5\n" +
            "15 10 1 2 3 5 10 5 2 0 0 0 0 0 0 # a comment\n" +
            "\n" +
            "NOT_AN_APPLY 1 1 1 1 1 1 1 1 1 1 1 1 1 1\n" +
            "CRITICAL_PCT 1 1 1 1 1 1 9 1 1 1 1 1 1 1\n" + // level 9 > 5
            "MAX_SP 1 2 3\n" +
            "MAX_SP 1 1 1 1 1 40000 1 1 1 1 1 1 1 1\n" + // above a bonus value (short)
            "MAX_HP 70 100 200 300 400 600 0 5 5 5 5 5 5 5\n", // the same apply again: the last one counts
            (line, _) => skipped.Add(line));

        rows.Select(r => r.Apply).Should().Equal(MAX_HP, CRITICAL);
        rows[0].Probability.Should().Be(70);
        rows[1].Values.Should().Equal(1, 2, 3, 5, 10);
        rows[1].MaxLevelBySet.Should().Equal([5, 2, 0, 0, 0, 0, 0, 0]);
        skipped.Should().Equal(5, 6, 7, 8);
    }

    public static TheoryData<byte, byte, int> Sets => new()
    {
        { (byte)EItemType.WEAPON, 0, 0 }, { (byte)EItemType.WEAPON, 6, -1 }, // arrows take none
        { (byte)EItemType.ARMOR, 0, 1 }, { (byte)EItemType.ARMOR, 1, 5 }, { (byte)EItemType.ARMOR, 2, 6 },
        { (byte)EItemType.ARMOR, 3, 2 }, { (byte)EItemType.ARMOR, 4, 3 }, { (byte)EItemType.ARMOR, 5, 4 },
        { (byte)EItemType.ARMOR, 6, 7 }, { (byte)EItemType.COSTUME, 0, 1 }, { (byte)EItemType.COSTUME, 1, 5 },
        { (byte)EItemType.USE, 0, -1 }, { (byte)EItemType.METIN, 0, -1 },
    };

    /// <summary>Body, head, shield, wrist, feet, neck, ear map to the columns weapon, body, wrist, foots, neck, head, shield, ear</summary>
    [Theory]
    [MemberData(nameof(Sets))]
    public void AttributeSet_AsTheOriginal(byte type, byte subtype, int set) =>
        ItemBonuses.AttributeSet(new ItemData { Type = type, Subtype = subtype }).Should().Be(set);

    /// <summary>Add: level 1 for 1-40, 2 for 41-90, 3 for 91-100; then the draw out of 40</summary>
    [Theory]
    [InlineData(40, 30, PENETRATE, 1)]
    [InlineData(41, 11, PENETRATE, 2)]
    [InlineData(90, 10, CRITICAL, 2)]
    [InlineData(91, 40, PENETRATE, 3)]
    [InlineData(100, 1, CRITICAL, 3)]
    public void Add_LevelAndBonusByTheRolls(int levelRoll, int draw, byte apply, short value)
    {
        var bonuses = Bonuses();

        ItemBonuses.Add(Table, Sword, bonuses, Rolls(levelRoll, draw));

        bonuses.Should().Equal(Bonuses(new ItemAttribute(apply, value)));
    }

    /// <summary>No bonus twice: one in the slots or in the proto's applies is out of the draw</summary>
    [Fact]
    public void Add_NeverABonusTheItemHas()
    {
        var bonuses = Bonuses(new ItemAttribute(PENETRATE, 1));
        ItemBonuses.Add(Table, Sword, bonuses, Rolls(1, 10)); // out of 10: critical only
        bonuses[1].Should().Be(new ItemAttribute(CRITICAL, 1));

        var critSword = new ItemData
        {
            Type = (byte)EItemType.WEAPON, Applies = [new ItemApplyData { Type = CRITICAL, Value = 5 }],
        };
        bonuses = Bonuses();
        // out of 30, penetration only: draw 1 is penetration; were the proto's critical not left out, it would be
        // critical (out of 40, critical first)
        ItemBonuses.Add(Table, critSword, bonuses, Rolls(1, 1));
        bonuses[0].Should().Be(new ItemAttribute(PENETRATE, 1));
    }

    /// <summary>The level is capped by the kind of item: penetration up to 3 on weapons, critical up to 2 on body armour</summary>
    [Fact]
    public void Put_LevelCappedByTheKind()
    {
        var bonuses = Bonuses(new ItemAttribute(MAX_HP, 1));
        ItemBonuses.Change(Table, Sword, bonuses, ItemBonuses.ChangeLevels, Rolls(100, 11));
        bonuses[0].Should().Be(new ItemAttribute(PENETRATE, 3), "level 5 drawn, 3 at most on a weapon");

        bonuses = Bonuses();
        ItemBonuses.Add(Table, Body, bonuses, Rolls(91, 61)); // level 3; out of 70, max HP 1-60, critical 61-70
        bonuses[0].Should().Be(new ItemAttribute(CRITICAL, 2), "2 at most on body armour");
    }

    /// <summary>5 normal bonuses at most; none left to draw puts nothing</summary>
    [Fact]
    public void Add_FiveAtMost_NothingWhenNoneLeft()
    {
        var full = Bonuses(new(1, 1), new(2, 1), new(3, 1), new(4, 1), new(5, 1));
        var copy = (ItemAttribute[])full.Clone();
        ItemBonuses.Add(Table, Sword, full, Rolls());
        full.Should().Equal(copy);

        var both = Bonuses(new ItemAttribute(PENETRATE, 1), new ItemAttribute(CRITICAL, 1));
        ItemBonuses.Add(Table, Sword, both, Rolls(1)); // the level rolled, then nothing to draw
        ItemBonuses.Count(both).Should().Be(2);
    }

    /// <summary>Change: as many as there were, drawn again (0/10/40/35/15 % by level); the rare ones kept; nothing with none</summary>
    [Fact]
    public void Change_SameNumber_RareKept()
    {
        var bonuses = Bonuses(new ItemAttribute(MAX_HP, 1), new ItemAttribute(5, 1));
        bonuses[5] = new ItemAttribute(CRITICAL, 7);

        ItemBonuses.Change(Table, Sword, bonuses, ItemBonuses.ChangeLevels, Rolls(5, 11, 100, 1));

        bonuses.Should().Equal(Bonuses(new ItemAttribute(PENETRATE, 2), new ItemAttribute(CRITICAL, 10),
            default, default, default, new ItemAttribute(CRITICAL, 7)), "level 2, then level 5");

        var none = Bonuses();
        ItemBonuses.Change(Table, Sword, none, ItemBonuses.ChangeLevels, Rolls());
        none.Should().Equal(Bonuses());
    }

    /// <summary>Rare: drawn evenly at level 5 (or the kind's highest), never twice, 2 at most; a normal one does not count</summary>
    [Fact]
    public void AddRare_EvenDraw_Level5_TwoAtMost()
    {
        var bonuses = Bonuses(new ItemAttribute(CRITICAL, 1));

        ItemBonuses.AddRare(Table, Sword, bonuses, Rolls(0)).Should().BeTrue(); // [critical, penetration]
        ItemBonuses.AddRare(Table, Sword, bonuses, Rolls(0)).Should().BeTrue(); // [penetration]
        ItemBonuses.AddRare(Table, Sword, bonuses, Rolls()).Should().BeFalse();

        bonuses[5].Should().Be(new ItemAttribute(CRITICAL, 10));
        bonuses[6].Should().Be(new ItemAttribute(PENETRATE, 3), "level 3 at most on a weapon");
        ItemBonuses.AddRare(Table, new ItemData { Type = (byte)EItemType.USE }, Bonuses(), Rolls()).Should().BeFalse();
    }

    /// <summary>A kind with no rare row: the change is refused and the rare bonuses stay (the original would clear them and crash)</summary>
    [Fact]
    public void ChangeRare_NoRowForTheKind_RefusedRareKept()
    {
        var bonuses = Bonuses();
        bonuses[5] = new ItemAttribute(CRITICAL, 10);
        var weaponsOnly = ItemAttributeTables.Parse("CRITICAL_PCT 10 1 2 3 5 10 5 0 0 0 0 0 0 0");

        ItemBonuses.ChangeRare(weaponsOnly, Body, bonuses, Rolls()).Should().BeFalse();

        bonuses[5].Should().Be(new ItemAttribute(CRITICAL, 10));
    }

    [Fact]
    public void ChangeRare_SameNumber_FalseWithNone()
    {
        var bonuses = Bonuses();
        bonuses[5] = new ItemAttribute(CRITICAL, 10);

        ItemBonuses.ChangeRare(Table, Sword, bonuses, Rolls(1)).Should().BeTrue();

        bonuses[5].Should().Be(new ItemAttribute(PENETRATE, 3));
        bonuses[6].Should().Be(default(ItemAttribute));
        ItemBonuses.ChangeRare(Table, Sword, Bonuses(), Rolls()).Should().BeFalse();
    }
}
