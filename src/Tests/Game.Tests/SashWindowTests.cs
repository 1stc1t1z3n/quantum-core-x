using AwesomeAssertions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets.Sash;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.PlayerUtils;
using QuantumCore.Game.Persistence;
using QuantumCore.Tests;
using Xunit;

#pragma warning disable xUnit1026 // the provider of a theory is read by InitializeAsync (TestDatabases.CurrentProvider)

namespace Game.Tests;

/// <summary>
/// F2-04, the sash window at the NPC: combination and absorption, with the database of
/// <see cref="ItemDropPersistenceTests"/> (one write unit: items and gold together or not at all)
/// </summary>
public partial class ItemDropPersistenceTests
{
    private const uint SASH_1 = 85001, SASH_2 = 85002; // grades 1 and 2 (SASH is 85004, grade 4)
    private const uint PLATE = 11290; // a body armour
    private static readonly SashRequestHandler SashHandler = new();

    private IEntity _sashNpc = null!;

    private void SashProtos()
    {
        foreach (var (vnum, grade) in new[] { (SASH_1, 1), (SASH_2, 2) })
        {
            _itemManager.GetItem(vnum).Returns(new ItemData
            {
                Id = vnum, Size = 1, Type = (byte)EItemType.COSTUME, Subtype = (byte)EItemSubtype.COSTUME_SASH,
                Values = [grade, 0, 0, 0, 0, 0],
            });
        }

        _itemManager.GetItem(PLATE).Returns(new ItemData
        {
            Id = PLATE, Size = 1, Type = (byte)EItemType.ARMOR, Subtype = 0, Values = [8, 40, 0, 0, 0, 6],
        });
    }

    /// <summary>The NPC (100 away) opens the window; the player has <paramref name="gold"/></summary>
    private void OpenSashWindow(bool combination, uint gold = 1_000_000)
    {
        SashProtos();
        _sashNpc = Substitute.For<IEntity>();
        _sashNpc.PositionX.Returns(100);
        _player.Map = Substitute.For<IMap>();
        _sashNpc.Map.Returns(_player.Map);
        _player.SetPoint(EPoint.GOLD, gold);
        _player.SashWindow.Open(_player, _sashNpc, combination);
        _player.SashWindow.IsOpen.Should().BeTrue();
    }

    private async Task<ItemInstance> GiveAsync(uint vnum, int absorption = 0, params ItemAttribute[] bonuses)
    {
        var item = new ItemInstance { ItemId = vnum, Count = 1 };
        item.Sockets[0] = absorption;
        bonuses.CopyTo(item.Attributes, 0);
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        return item;
    }

    private Task SashAsync(SashAction action, ItemInstance? item = null, byte slot = 0) =>
        SashHandler.ExecuteAsync(new GamePacketContext<SashRequest>(new SashRequest
        {
            Action = action, Slot = slot, ItemWindow = item?.Window ?? WindowType.INVENTORY,
            ItemCell = (ushort)(item?.Position ?? 0),
        }, _connection));

    private async Task AddBothAsync(ItemInstance first, ItemInstance second)
    {
        await SashAsync(SashAction.Add, first, 0);
        await SashAsync(SashAction.Add, second, 1);
    }

    private SashReply[] SashReplies() =>
        [.. _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<SashReply>()];

    private async Task<bool> RowExistsAsync(ItemInstance item)
    {
        await Queue.FlushAsync();
        return await _db.Items.AsNoTracking().AnyAsync(x => x.Id == item.Id);
    }

    /// <summary>Rules table: grade → result vnum, absorption range, price and chance, as the original (cap 20)</summary>
    [Theory]
    [InlineData(1, 0, 5, 5, 100_000u, 80)]
    [InlineData(2, 0, 10, 10, 200_000u, 70)]
    [InlineData(3, 0, 11, 19, 300_000u, 50)] // drawn 12 to 19
    [InlineData(4, 11, 11, 16, 500_000u, 30)] // drawn 12 to 16
    [InlineData(4, 17, 17, 20, 500_000u, 30)] // the original goes to 22; our cap is 20
    public void Combination_Rules(int grade, int current, int min, int max, uint price, int chance)
    {
        Sash.CombineAbsorption(grade, current).Should().Be((min, max));
        (Sash.CombinePrice(grade), Sash.CombineChance(grade)).Should().Be((price, chance));
    }

    [Fact]
    public async Task Combine_Success_FirstBecomesTheNextGrade_SecondGone_GoldTaken()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1, new ItemAttribute((byte)EApplyType.MAX_HP, 300));
        first.Sockets[1] = (int)WEAPON_A;
        var second = await GiveAsync(SASH_1, 1);
        var cell = first.Position;
        _player.RollInclusive = (min, _) => min; // 1 of 100: success

        await AddBothAsync(first, second);
        SashReplies().Last().Should().BeEquivalentTo(new
        {
            Event = SashEvent.Added, Slot = (byte)1, Price = 100_000u, ResultVnum = SASH_2, MinAbsorption = 5u,
            MaxAbsorption = 5u,
        });
        await SashAsync(SashAction.Refine);

        first.ItemId.Should().Be(SASH_2);
        first.Sockets[..2].Should().Equal(5, (int)WEAPON_A);
        first.Attributes[0].Should().Be(new ItemAttribute((byte)EApplyType.MAX_HP, 300));
        _player.Inventory.GetItem((ushort)cell).Should().BeSameAs(first);
        _player.Inventory.Items.Should().NotContain(second);
        var row = await RowAsync(first);
        (row.ItemId, row.Position).Should().Be((SASH_2, cell));
        (await RowExistsAsync(second)).Should().BeFalse();
        (await DbGoldAsync()).Should().Be(900_000);
        SashReplies().Last().Should().BeEquivalentTo(new { Event = SashEvent.Refined, MaxAbsorption = 100u });
    }

    [Fact]
    public async Task Combine_Failure_OnlyTheSecondGoes_GoldTakenAnyway()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        var second = await GiveAsync(SASH_1, 1);
        _player.RollInclusive = (_, max) => max; // 100 of 100: above 80, failure

        await AddBothAsync(first, second);
        await SashAsync(SashAction.Refine);

        (first.ItemId, first.Sockets[0]).Should().Be((SASH_1, 1));
        (await RowExistsAsync(second)).Should().BeFalse();
        (await RowAsync(first)).ItemId.Should().Be(SASH_1);
        (await DbGoldAsync()).Should().Be(900_000);
        SashReplies().Last().Should().BeEquivalentTo(new { Event = SashEvent.Refined, MaxAbsorption = 0u });
    }

    /// <summary>Grade 4 at 18 %: drawn 19 to 20 (the cap), never more; a sash at 20 % does not go in</summary>
    [Fact]
    public async Task Combine_Grade4_CappedAt20_AndASashAt20IsRefused()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH, 18);
        var second = await GiveAsync(SASH, 11);
        var draws = new List<(int, int)>();
        _player.RollInclusive = (min, max) =>
        {
            draws.Add((min, max));
            return draws.Count == 1 ? 1 : max;
        };

        await AddBothAsync(first, second);
        await SashAsync(SashAction.Refine);

        draws.Should().Equal((1, 100), (19, 20));
        (first.ItemId, first.Sockets[0]).Should().Be((SASH, 20));
        (await RowAsync(first)).Socket0.Should().Be(20);

        var third = await GiveAsync(SASH, 11);
        await SashAsync(SashAction.Add, first, 0);
        await SashAsync(SashAction.Add, third, 1);
        SashReplies().Last().Event.Should().Be(SashEvent.Refined, "the 20 % sash was not added");
    }

    [Fact]
    public async Task Combine_DifferentGrades_Refused()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        var other = await GiveAsync(SASH_2, 5);

        await AddBothAsync(first, other);

        SashReplies().Should().ContainSingle(r => r.Event == SashEvent.Added).Which.Slot.Should().Be(0);
    }

    /// <summary>
    /// Absorption: the weapon's bonuses go to the sash (negatives at 0), its vnum to socket 1 and the absorption,
    /// still 0, is written now (grade 4: 11). The weapon goes; no gold, as the original.
    /// </summary>
    [Fact]
    public async Task Absorb_WeaponBonusesToTheSash_WeaponGone_Free()
    {
        OpenSashWindow(combination: false);
        var sash = await GiveAsync(SASH);
        var weapon = await GiveAsync(WEAPON_A, 0, new ItemAttribute((byte)EApplyType.MAX_HP, 500),
            new ItemAttribute((byte)EApplyType.STR, -5));

        await AddBothAsync(sash, weapon);
        await SashAsync(SashAction.Refine);

        sash.Sockets[..2].Should().Equal(11, (int)WEAPON_A);
        sash.Attributes[..2].Should().Equal(new ItemAttribute((byte)EApplyType.MAX_HP, 500),
            new ItemAttribute((byte)EApplyType.STR, 0));
        var row = await RowAsync(sash);
        (row.Socket0, row.Socket1, row.AttrValue1).Should().Be((11, (int)WEAPON_A, (short)0));
        (await RowExistsAsync(weapon)).Should().BeFalse();
        (await DbGoldAsync()).Should().Be(1_000_000);
        _player.SashWindow.Holds(sash).Should().BeFalse("the window is empty again");
        SashReplies().Last().Should().BeEquivalentTo(new { Event = SashEvent.Refined, MaxAbsorption = 1u });
    }

    [Theory]
    [InlineData(STONE)] // not a weapon nor a body armour
    [InlineData(SASH_1)]
    public async Task Absorb_OnlyWeaponsAndBodyArmours(uint vnum)
    {
        OpenSashWindow(combination: false);
        var sash = await GiveAsync(SASH);
        var other = await GiveAsync(vnum);
        var plate = await GiveAsync(PLATE);

        await AddBothAsync(sash, other);
        _player.SashWindow.Holds(other).Should().BeFalse();
        await SashAsync(SashAction.Add, plate, 1);
        _player.SashWindow.Holds(plate).Should().BeTrue("a body armour goes in");
    }

    [Fact]
    public async Task Absorb_ASashThatAbsorbedAlready_Refused()
    {
        OpenSashWindow(combination: false);
        var sash = await GiveAsync(SASH, 11);
        sash.Sockets[1] = (int)PLATE;

        await SashAsync(SashAction.Add, sash, 0);

        _player.SashWindow.Holds(sash).Should().BeFalse();
    }

    /// <summary>Rule 3: forged requests change nothing (items, gold, database)</summary>
    [Fact]
    public async Task Forged_EmptyCell_EquippedItem_TheSameItemTwice_Refused()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        var worn = await GiveAsync(SASH_1, 1);
        await UseAsync(worn);
        _player.Inventory.EquipmentWindow.Sash.Should().BeSameAs(worn);

        await SashAsync(SashAction.Add, new ItemInstance { Window = WindowType.INVENTORY, Position = 40 }, 0);
        await SashAsync(SashAction.Add, worn, 0);
        _player.SashWindow.Holds(worn).Should().BeFalse("worn, not in the bag");
        await SashAsync(SashAction.Add, first, 0);
        await SashAsync(SashAction.Add, first, 1);
        await SashAsync(SashAction.Add, first, 7); // no such slot
        await SashAsync(SashAction.Refine);

        SashReplies().Count(r => r.Event == SashEvent.Added).Should().Be(1);
        SashReplies().Should().NotContain(r => r.Event == SashEvent.Refined);
        (first.ItemId, _player.GetPoint(EPoint.GOLD)).Should().Be((SASH_1, 1_000_000u));
    }

    [Fact]
    public async Task Forged_NotEnoughGold_NothingChanges()
    {
        OpenSashWindow(combination: true, gold: 99_999);
        var first = await GiveAsync(SASH_1, 1);
        var second = await GiveAsync(SASH_1, 1);
        _player.RollInclusive = (min, _) => min;

        await AddBothAsync(first, second);
        await SashAsync(SashAction.Refine);

        first.ItemId.Should().Be(SASH_1);
        (await RowExistsAsync(second)).Should().BeTrue();
        (await DbGoldAsync()).Should().Be(99_999);
        SashReplies().Should().NotContain(r => r.Event == SashEvent.Refined);
    }

    [Theory]
    [InlineData(2000, false, true)]
    [InlineData(2001, false, false)]
    [InlineData(100, true, false)] // the NPC on another map
    public async Task Forged_FarFromTheNpc_NothingChanges(int npcX, bool otherMap, bool refined)
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        var second = await GiveAsync(SASH_1, 1);
        _player.RollInclusive = (min, _) => min;
        await AddBothAsync(first, second);
        _sashNpc.PositionX.Returns(npcX);
        if (otherMap) _sashNpc.Map.Returns(Substitute.For<IMap>());

        await SashAsync(SashAction.Refine);

        first.ItemId.Should().Be(refined ? SASH_2 : SASH_1);
        _player.GetPoint(EPoint.GOLD).Should().Be(refined ? 900_000u : 1_000_000u);
    }

    /// <summary>
    /// The items in the window stay put (no move, drop, use); one that leaves anyway (a GM command) makes the
    /// refine do nothing, since it checks again where each item is
    /// </summary>
    [Fact]
    public async Task Materials_StayPut_AndAMovedOneStopsTheRefine()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        var second = await GiveAsync(SASH_1, 1);
        _player.RollInclusive = (min, _) => min;
        await AddBothAsync(first, second);

        _player.IsHeld(second).Should().BeTrue();
        _player.CanUnequip(second).Should().BeFalse("ItemMove, ItemDestroy and drop check it");
        (await _player.TakeItemAsync(second, 1)).Should().BeFalse("a quest does not take it either");
        await UseAsync(second);
        _player.Inventory.EquipmentWindow.Sash.Should().BeNull("a material is not worn");

        _player.RemoveItem(second); // gone some other way
        await SashAsync(SashAction.Refine);

        first.ItemId.Should().Be(SASH_1);
        _player.GetPoint(EPoint.GOLD).Should().Be(1_000_000u);
    }

    [Fact]
    public async Task CloseAndDeath_EmptyTheWindow()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        await SashAsync(SashAction.Add, first, 0);

        await SashAsync(SashAction.Close);
        (_player.SashWindow.IsOpen, _player.IsHeld(first)).Should().Be((false, false));

        _player.SashWindow.Open(_player, _sashNpc, true);
        await SashAsync(SashAction.Add, first, 0);
        _player.Die();
        (_player.SashWindow.IsOpen, _player.IsHeld(first)).Should().Be((false, false));
        SashReplies().Last().Event.Should().Be(SashEvent.Close);
    }

    /// <summary>
    /// The database refuses the combination: the first sash keeps vnum and absorption, the second stays, the gold
    /// too (memory and database), and the player is disconnected (ADR-003)
    /// </summary>
    [Fact]
    public async Task Combine_RefusedByTheDatabase_NothingChanges()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        var second = await GiveAsync(SASH_1, 1);
        _player.RollInclusive = (min, _) => min;
        (await DbGoldAsync()).Should().Be(1_000_000);
        await AddBothAsync(first, second);
        await FailOnAsync(FAIL_DELETE);

        await FluentActions.Awaiting(() => SashAsync(SashAction.Refine)).Should().ThrowAsync<DeadLetterException>();

        (first.ItemId, first.Sockets[0]).Should().Be((SASH_1, 1));
        _player.Inventory.GetItem((ushort)second.Position).Should().BeSameAs(second);
        _player.GetPoint(EPoint.GOLD).Should().Be(1_000_000u);
        await StopFailingAsync();
        (await RowAsync(first)).ItemId.Should().Be(SASH_1);
        (await RowExistsAsync(second)).Should().BeTrue();
        (await DbGoldNowAsync()).Should().Be(1_000_000);
        Queue.DeadLettered.Should().Be(1);
        _connection.Received().Close();
    }

    /// <summary>
    /// Review of #139: a gold change while the refused combination waits for its commit (a pickup in the tick) stays;
    /// only the price comes back. Before, the gold read before the charge was put back and the change was lost.
    /// </summary>
    [Fact]
    public async Task Combine_Refused_GivesBackOnlyThePrice_AGoldChangeMeanwhileStays()
    {
        OpenSashWindow(combination: true);
        var first = await GiveAsync(SASH_1, 1);
        var second = await GiveAsync(SASH_1, 1);
        _player.RollInclusive = (min, _) => min;
        await AddBothAsync(first, second);
        await FailOnAsync(FAIL_DELETE);
        void GoldChangesMeanwhile(uint _, long __) => _player.Player.Gold += 7;
        Queue.PlayerDeadLettered += GoldChangesMeanwhile; // runs before the combination's commit fails
        try
        {
            await FluentActions.Awaiting(() => SashAsync(SashAction.Refine)).Should().ThrowAsync<DeadLetterException>();
        }
        finally
        {
            Queue.PlayerDeadLettered -= GoldChangesMeanwhile;
        }

        _player.GetPoint(EPoint.GOLD).Should().Be(1_000_007u, "1 000 000 − 100 000 + 7 + 100 000");
    }

    // F2-24: the cleaning scroll, a detachment with VALUE0 7 (the original's SASH_CLEAN_ATTR_VALUE0; 85009)
    private const uint CLEAN_SCROLL = 85009, BOW = 2000;

    /// <summary>A grade 4 sash at 17 % that absorbed the plate, with two bonuses; and a cleaning scroll</summary>
    private async Task<(ItemInstance Scroll, ItemInstance Sash)> GiveScrollAndAbsorbedSashAsync()
    {
        SashProtos();
        _itemManager.GetItem(CLEAN_SCROLL).Returns(new ItemData
        {
            Id = CLEAN_SCROLL, Size = 1, Type = (byte)EItemType.USE, Subtype = 14, Values = [7, 0, 0, 0, 0, 0],
        });
        _itemManager.GetItem(BOW).Returns(new ItemData
        {
            Id = BOW, Size = 1, Type = (byte)EItemType.WEAPON, Subtype = 2, WearFlags = (uint)EWearFlags.WEAPON,
        });
        var sash = await GiveAsync(SASH, 17, new ItemAttribute((byte)EApplyType.MAX_HP, 500),
            new ItemAttribute((byte)EApplyType.CRITICAL_PCT, 5));
        sash.Sockets[Sash.ABSORBED_SOCKET] = (int)PLATE;
        Queue.SaveItem(sash);
        var scroll = await GiveAsync(CLEAN_SCROLL);
        await Queue.FlushAsync();
        return (scroll, sash);
    }

    private async Task SashUnchangedAsync(ItemInstance scroll, ItemInstance sash)
    {
        sash.Sockets[..2].Should().Equal(17, (int)PLATE);
        sash.Attributes[0].Should().Be(new ItemAttribute((byte)EApplyType.MAX_HP, 500));
        _player.Inventory.Items.Should().Contain(scroll);
        var row = await RowAsync(sash);
        (row.Socket0, row.Socket1, row.AttrType0, row.AttrValue0).Should()
            .Be((17, (int)PLATE, (byte)EApplyType.MAX_HP, (short)500));
        (await RowExistsAsync(scroll)).Should().BeTrue("the scroll is not used up");
    }

    [Theory] // on the three providers
    [MemberData(nameof(TestDatabases.All), MemberType = typeof(TestDatabases))]
    public async Task CleanScroll_SashForgetsTheItemAndTheBonuses_KeepsGradeAndAbsorption(DatabaseProvider provider)
    {
        var (scroll, sash) = await GiveScrollAndAbsorbedSashAsync();

        await UseOnAsync(scroll, sash);

        (sash.ItemId, sash.Sockets[0], sash.Sockets[Sash.ABSORBED_SOCKET]).Should().Be((SASH, 17, 0));
        sash.Attributes.Should().OnlyContain(x => x.Type == 0 && x.Value == 0);
        _player.Inventory.Items.Should().NotContain(scroll);
        var row = await RowAsync(sash);
        (row.ItemId, row.Socket0, row.Socket1, row.AttrType0, row.AttrType1).Should().Be((SASH, 17, 0, (byte)0, (byte)0));
        (await RowExistsAsync(scroll)).Should().BeFalse();

        // and it can absorb again
        OpenSashWindow(combination: false);
        await SashAsync(SashAction.Add, sash, 0);
        _player.SashWindow.Holds(sash).Should().BeTrue();
    }

    /// <summary>
    /// Refused, nothing used up: a sash that absorbed nothing, an item that is not a sash (the original cleaned a bow,
    /// subtype 2 as the sash's), a worn sash or one in the sash window
    /// </summary>
    [Theory]
    [InlineData("nothing absorbed")]
    [InlineData("bow")]
    [InlineData("worn")]
    [InlineData("in the window")]
    public async Task CleanScroll_Refused_NothingUsedUp(string why)
    {
        var (scroll, sash) = await GiveScrollAndAbsorbedSashAsync();
        var target = sash;
        switch (why)
        {
            case "nothing absorbed":
                target = await GiveAsync(SASH, 17, new ItemAttribute((byte)EApplyType.MAX_HP, 500));
                break;
            case "bow":
                target = await GiveAsync(BOW, 0, new ItemAttribute((byte)EApplyType.MAX_HP, 500));
                target.Sockets[Sash.ABSORBED_SOCKET] = (int)PLATE;
                break;
            case "worn":
                await UseAsync(sash);
                _player.Inventory.EquipmentWindow.Sash.Should().BeSameAs(sash);
                break;
            case "in the window":
                OpenSashWindow(combination: true);
                await SashAsync(SashAction.Add, sash, 0);
                _player.SashWindow.Holds(sash).Should().BeTrue();
                break;
        }

        var attributes = (ItemAttribute[])target.Attributes.Clone();
        var sockets = (int[])target.Sockets.Clone();

        await UseOnAsync(scroll, target);

        (target.Sockets, target.Attributes).Should().BeEquivalentTo((sockets, attributes));
        scroll.Count.Should().Be(1);
        _player.Inventory.Items.Should().Contain(scroll);
        (await RowExistsAsync(scroll)).Should().BeTrue();
    }

    /// <summary>The database refuses the unit (the sash's update or the scroll's delete): both stay as they were</summary>
    [Theory]
    [InlineData(FAIL_UPDATE)]
    [InlineData(FAIL_DELETE)]
    public async Task CleanScroll_DeadLetter_ScrollAndSashAsTheyWere(string trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        var (scroll, sash) = await GiveScrollAndAbsorbedSashAsync();
        await FailOnAsync(trigger);

        await FluentActions.Awaiting(() => UseOnAsync(scroll, sash)).Should().ThrowAsync<DeadLetterException>();

        await StopFailingAsync();
        await SashUnchangedAsync(scroll, sash);
    }

    /// <summary>
    /// The process stops before the unit is committed (shutdown timeout): the use is refused, memory and database keep
    /// the scroll and the sash as they were; never the scroll gone with the sash still full, nor the other way round
    /// </summary>
    [Fact]
    public async Task CleanScroll_KilledBeforeTheCommit_ScrollAndSashAsTheyWere()
    {
        var (scroll, sash) = await GiveScrollAndAbsorbedSashAsync();

        await StopWhileTheCommitIsAwaitedAsync(FAIL_UPDATE, () => UseOnAsync(scroll, sash));

        await StopFailingAsync();
        sash.Sockets[..2].Should().Equal(17, (int)PLATE);
        _player.Inventory.Items.Should().Contain(scroll);
        var row = await _db.Items.AsNoTracking().SingleAsync(x => x.Id == sash.Id, TestContext.Current.CancellationToken); // the queue is gone: read directly
        (row.Socket1, row.AttrType0).Should().Be(((int)PLATE, (byte)EApplyType.MAX_HP));
        (await _db.Items.AsNoTracking().AnyAsync(x => x.Id == scroll.Id, TestContext.Current.CancellationToken)).Should().BeTrue();
    }
}
