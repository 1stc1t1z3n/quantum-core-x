using AwesomeAssertions;
using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using CsCheck;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Entities;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.API.Game.World;
using QuantumCore.API.Packets;
using QuantumCore.API.Packets.Refine;
using QuantumCore.Game.PacketHandlers.Game;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.PlayerUtils;
using Xunit;

namespace Game.Tests;

/// <summary>
/// F2-03, the refine at the blacksmith and with scrolls (docs/design/melhoria-de-itens.md), with invented tables and
/// the database of <see cref="ItemDropPersistenceTests"/>: one write unit for the item, the materials and the yang.
/// </summary>
public partial class ItemDropPersistenceTests
{
    private const uint REFINE_0 = 5000, REFINE_3 = 5003, MAT_A = 9001, MAT_B = 9002, BLESSING = 9100, DESTROY_SCROLL = 9101, FIXED_SCROLL = 9102, LEVELS_SCROLL = 9103;
    private const ushort REFINE_SET = 7;
    private const uint REFINE_COST = 10_000;
    private static readonly RefineRequestHandler RefineHandler = new();

    private IEntity _smith = null!;

    /// <summary>Four levels of one weapon (5000 to 5003, the last without a next one), a set of 3 + 1 materials</summary>
    private void RefineSetup(int probability = 60, uint gold = 100_000)
    {
        for (var i = 0u; i < 4; i++)
        {
            _itemManager.GetItem(REFINE_0 + i).Returns(new ItemData
            {
                Id = REFINE_0 + i, Name = $"Sword+{i}", Size = 1, Type = (byte)EItemType.WEAPON,
                WearFlags = (uint)EWearFlags.WEAPON, UpgradeId = i < 3 ? REFINE_0 + i + 1 : 0, UpgradeSet = REFINE_SET,
            });
        }

        var tables = _services.GetRequiredService<RefineTables>();
        tables.Rows = new Dictionary<ushort, RefineRow>
        {
            [REFINE_SET] = new(REFINE_COST, probability, [new(MAT_A, 3), new(MAT_B, 1)]),
        };
        tables.Scrolls = new Dictionary<uint, RefineScroll>
        {
            [BLESSING] = new(RefineScrollKind.Blessing, []), [DESTROY_SCROLL] = new(RefineScrollKind.Destroy, []),
            [FIXED_SCROLL] = new(RefineScrollKind.Fixed, [100], 0, 1),
            [LEVELS_SCROLL] = new(RefineScrollKind.Levels, [100, 90, 80, 70, 60, 50, 40, 30, 20]),
        };
        _smith = Substitute.For<IEntity>();
        _smith.PositionX.Returns(100);
        _player.Map = Substitute.For<IMap>();
        _smith.Map.Returns(_player.Map);
        _player.SetPoint(EPoint.GOLD, gold);
    }

    private async Task<ItemInstance> GiveCountAsync(uint vnum, byte count)
    {
        var item = new ItemInstance { ItemId = vnum, Count = count };
        (await _player.Inventory.PlaceItemAsync(item)).Should().BeTrue();
        return item;
    }

    private Task ConfirmAsync(ItemInstance item, byte type = 0) =>
        RefineHandler.ExecuteAsync(new GamePacketContext<RefineRequest>(
            new RefineRequest { Position = (byte)item.Position, Type = type }, _connection));

    private RefineInformation[] RefineOffers() =>
        [.. _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<RefineInformation>()];

    private string[] Said() =>
        [.. _connection.ReceivedCalls().SelectMany(c => c.GetArguments()).OfType<ChatOutcoming>().Select(c => c.Message)];

    private uint Total(uint vnum) => (uint)_player.Inventory.Items.Where(x => x.ItemId == vnum).Sum(x => x.Count);

    // ---- the rules (pure) ----

    [Theory]
    [InlineData(null, true, true, RefineOutcome.Upgraded)]
    [InlineData(null, false, true, RefineOutcome.Destroyed)]
    [InlineData(RefineScrollKind.Blessing, true, false, RefineOutcome.Upgraded)]
    [InlineData(RefineScrollKind.Blessing, false, true, RefineOutcome.Downgraded)]
    [InlineData(RefineScrollKind.Blessing, false, false, RefineOutcome.Unchanged)] // +0: nothing below
    [InlineData(RefineScrollKind.Destroy, false, true, RefineOutcome.Destroyed)]
    [InlineData(RefineScrollKind.Destroy, true, true, RefineOutcome.Upgraded)]
    [InlineData(RefineScrollKind.Fixed, false, true, RefineOutcome.Downgraded)]
    [InlineData(RefineScrollKind.Levels, false, false, RefineOutcome.Unchanged)]
    public void Refine_Decide_Table(RefineScrollKind? scroll, bool success, bool lower, RefineOutcome expected) =>
        Refine.Decide(scroll, success, lower).Should().Be(expected);

    [Theory]
    [InlineData(1, 60, true)]
    [InlineData(60, 60, true)] // the chance itself still works
    [InlineData(61, 60, false)]
    [InlineData(100, 99, false)]
    [InlineData(100, 100, true)]
    public void Refine_Succeeds_Boundaries(int roll, int probability, bool expected) =>
        Refine.Succeeds(roll, probability).Should().Be(expected);

    /// <summary>Only a scroll that cannot fail is shown without a warning</summary>
    [Theory]
    [InlineData(100, 5)]
    [InlineData(80, 2)]
    public void Refine_FixedScroll_WarnsUnlessItCannotFail(int chance, byte type) =>
        Refine.ClientType(new RefineScroll(RefineScrollKind.Fixed, [chance])).Should().Be(type);

    // ---- the offer ----

    [Fact]
    public async Task Offer_AStack_Refused()
    {
        RefineSetup();
        var stack = await GiveCountAsync(REFINE_0, 2);

        _player.Refinement.OpenAtNpc(_player, _smith, stack);

        RefineOffers().Should().BeEmpty();
        Said().Should().ContainSingle(x => x.Contains("Separa a pilha"));
    }

    [Fact]
    public async Task Offer_TheNextItemHasAnotherSize_Refused()
    {
        RefineSetup();
        _itemManager.GetItem(REFINE_0 + 1)!.Size = 2;
        var sword = await GiveCountAsync(REFINE_0, 1);

        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        RefineOffers().Should().BeEmpty();
    }

    [Fact]
    public async Task Offer_ShowsTheRealNumbers_AndChangesNothing()
    {
        RefineSetup(probability: 60);
        var sword = await GiveCountAsync(REFINE_0, 1);

        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        var offer = RefineOffers().Should().ContainSingle().Subject;
        (offer.Type, offer.Position, offer.SourceVnum, offer.ResultVnum, offer.Cost, offer.Probability,
            offer.MaterialCount).Should().Be((0, (byte)sword.Position, REFINE_0, REFINE_0 + 1, (int)REFINE_COST, 60, 2));
        (offer.Materials[0].Vnum, offer.Materials[0].Count, offer.Materials[1].Vnum, offer.Materials[1].Count)
            .Should().Be((MAT_A, 3u, MAT_B, 1u));
        (sword.ItemId, _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0, 100_000u));
    }

    [Fact]
    public async Task Offer_ItemAtTheMaximum_Refused()
    {
        RefineSetup();
        var top = await GiveCountAsync(REFINE_3, 1);

        _player.Refinement.OpenAtNpc(_player, _smith, top);

        RefineOffers().Should().BeEmpty();
        Said().Should().ContainSingle(x => x.Contains("nível máximo"));
    }

    [Fact]
    public async Task Offer_NoRowInTheTable_Refused()
    {
        RefineSetup();
        _services.GetRequiredService<RefineTables>().Rows = new Dictionary<ushort, RefineRow>
        {
            [99] = new(1, 50, []),
        };
        var sword = await GiveCountAsync(REFINE_0, 1);

        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        RefineOffers().Should().BeEmpty();
        Said().Should().ContainSingle(x => x.Contains("não pode ser melhorado"));
    }

    [Fact]
    public async Task Offer_WornOrForeignItem_Refused()
    {
        RefineSetup();
        var worn = new ItemInstance { ItemId = REFINE_0, Count = 1, Window = WindowType.EQUIPMENT, Position = 4 };
        var foreign = new ItemInstance { ItemId = REFINE_0, Count = 1, PlayerId = 77, Position = 0 };

        _player.Refinement.OpenAtNpc(_player, _smith, worn);
        _player.Refinement.OpenAtNpc(_player, _smith, foreign);

        RefineOffers().Should().BeEmpty();
        Said().Should().HaveCount(2).And.OnlyContain(x => x.Contains("mudou de sítio"));
    }

    [Fact]
    public async Task Offer_AnItemWithAWriteInFlight_Refused()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        _player.Bag.Mark(sword);

        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        RefineOffers().Should().BeEmpty();
        Said().Should().ContainSingle(x => x.Contains("não está disponível"));
    }

    [Fact]
    public async Task Offer_TheBlacksmithIsFar_Refused()
    {
        RefineSetup();
        _smith.PositionX.Returns(ItemRefinement.MAX_DISTANCE + 500);
        var sword = await GiveCountAsync(REFINE_0, 1);

        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        RefineOffers().Should().BeEmpty();
        Said().Should().ContainSingle(x => x.Contains("longe demais"));
    }

    // ---- the confirmation ----

    [Fact]
    public async Task Confirm_Success_NextVnum_KeepsSocketsAndBonuses_TakesMaterialsAndYang()
    {
        RefineSetup();
        var sword = await GiveAsync(REFINE_0, 7, new ItemAttribute(1, 5), new ItemAttribute(2, 9));
        var a1 = await GiveCountAsync(MAT_A, 2);
        var a2 = await GiveCountAsync(MAT_A, 4);
        var b = await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (min, _) => min; // success
        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        await ConfirmAsync(sword);

        (sword.ItemId, sword.Sockets[0], sword.Attributes[0], sword.Attributes[1])
            .Should().Be((REFINE_0 + 1, 7, new ItemAttribute(1, 5), new ItemAttribute(2, 9)));
        (Total(MAT_A), Total(MAT_B), _player.GetPoint(EPoint.GOLD)).Should().Be((3u, 0u, 90_000u));
        (await RowAsync(sword)).ItemId.Should().Be(REFINE_0 + 1);
        (await RowExistsAsync(b)).Should().BeFalse();
        (await DbGoldAsync()).Should().Be(90_000);
        Said().Should().Contain(x => x.Contains("correu bem")).And.Contain("RefineSuceeded");
        _ = (a1, a2);
    }

    [Fact]
    public async Task Confirm_Failure_AtTheBlacksmith_DestroysTheItem_MaterialsAndYangStillGo()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 2);
        _player.RollInclusive = (_, max) => max; // fails
        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        await ConfirmAsync(sword);

        _player.Inventory.GetItem((ushort)sword.Position).Should().BeNull();
        (Total(MAT_A), Total(MAT_B), _player.GetPoint(EPoint.GOLD)).Should().Be((0u, 1u, 90_000u));
        (await RowExistsAsync(sword)).Should().BeFalse();
        Said().Should().Contain(x => x.Contains("destruído")).And.Contain("RefineFailed");
    }

    [Fact]
    public async Task Confirm_BlessingScroll_FailureGoesOneLevelDown_ScrollUsed()
    {
        RefineSetup();
        var sword = await GiveAsync(REFINE_0 + 2, 3);
        var scroll = await GiveCountAsync(BLESSING, 2);
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (_, max) => max;
        _player.Refinement.OpenWithScroll(_player, scroll, sword);
        RefineOffers().Should().ContainSingle().Which.Type.Should().Be(2);

        await ConfirmAsync(sword, type: 2);

        (sword.ItemId, sword.Sockets[0], scroll.Count).Should().Be((REFINE_0 + 1, 3, (byte)1));
        (await RowAsync(sword)).ItemId.Should().Be(REFINE_0 + 1);
        (await RowAsync(scroll)).Count.Should().Be(1);
        (Total(MAT_A), Total(MAT_B), _player.GetPoint(EPoint.GOLD)).Should().Be((0u, 0u, 90_000u));
    }

    [Fact]
    public async Task Confirm_BlessingScroll_FailureAtLevel0_KeepsTheItem()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        var scroll = await GiveCountAsync(BLESSING, 1);
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (_, max) => max;
        _player.Refinement.OpenWithScroll(_player, scroll, sword);

        await ConfirmAsync(sword, type: 2);

        (sword.ItemId, Total(BLESSING)).Should().Be((REFINE_0, 0u));
        _player.Inventory.GetItem((ushort)sword.Position).Should().BeSameAs(sword);
    }

    [Fact]
    public async Task Confirm_DestroyScroll_FailureDestroysTheItem_ScrollUsed()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0 + 1, 1);
        await GiveCountAsync(DESTROY_SCROLL, 1);
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (_, max) => max;
        var scroll = _player.Inventory.Items.Single(x => x.ItemId == DESTROY_SCROLL);
        _player.Refinement.OpenWithScroll(_player, scroll, sword);
        RefineOffers().Single().Type.Should().Be(3);

        await ConfirmAsync(sword, type: 3);

        (_player.Inventory.Items.Any(x => ReferenceEquals(x, sword)), Total(DESTROY_SCROLL)).Should().Be((false, 0u));
        (await RowExistsAsync(sword)).Should().BeFalse();
    }

    [Fact]
    public async Task Offer_FixedScroll_ShowsItsOwnChance_AndOnlyWorksInItsLevels()
    {
        RefineSetup(probability: 10);
        var scroll = await GiveCountAsync(FIXED_SCROLL, 2);
        var low = await GiveCountAsync(REFINE_0 + 1, 1);
        var high = await GiveCountAsync(REFINE_0 + 2, 1); // outside 0 to 1

        _player.Refinement.OpenWithScroll(_player, scroll, high);
        RefineOffers().Should().BeEmpty();
        Said().Should().ContainSingle(x => x.Contains("nível de melhoria"));

        _player.Refinement.OpenWithScroll(_player, scroll, low);
        var offer = RefineOffers().Single();
        (offer.Probability, offer.Type).Should().Be((100, (byte)5));
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (_, max) => max; // 100 still works at 100 %
        await ConfirmAsync(low, type: 5);
        low.ItemId.Should().Be(REFINE_0 + 2);
    }

    [Fact]
    public async Task Offer_LevelsScroll_ChanceByTheLevelOfTheItem()
    {
        RefineSetup(probability: 5);
        var scroll = await GiveCountAsync(LEVELS_SCROLL, 3);
        var level2 = await GiveCountAsync(REFINE_0 + 2, 1);

        _player.Refinement.OpenWithScroll(_player, scroll, level2);

        RefineOffers().Single().Probability.Should().Be(80);
    }

    [Theory]
    [InlineData("Sword+0", 0)]
    [InlineData("Sword+7", 7)]
    [InlineData("Sword", 0)]
    [InlineData("A+B+12", 12)]
    [InlineData("Sword+x", 0)]
    public void Refine_Level_IsTheNumberAfterThePlus(string name, int level) =>
        Refine.Level(new ItemData { Name = name }).Should().Be(level);

    // ---- trades and the other windows (docs/design/trocas.md) ----

    [Fact]
    public async Task Offer_ItemInTheTradeWindow_Refused_AndSoIsAnyOfferWhileTrading()
    {
        RefineSetup();
        await GetReadyToTradeAsync();
        var sword = await HoldAsync(_player, REFINE_0);
        var other = await HoldAsync(_player, REFINE_0);
        await StartTradeAsync();
        await OfferAsync(_player, sword, 0);
        _player.IsHeld(sword).Should().BeTrue();

        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        _player.Refinement.OpenAtNpc(_player, _smith, other);

        RefineOffers().Should().BeEmpty();
        ChatsOf(_connection).Where(x => x.Contains("durante uma troca")).Should().HaveCount(2);
    }

    [Fact]
    public async Task Confirm_TheTradeOpenedAfterTheOffer_Refused_NothingChanges()
    {
        RefineSetup();
        await GetReadyToTradeAsync(gold: 100_000);
        _smith.Map.Returns(_player.Map);
        var sword = await HoldAsync(_player, REFINE_0);
        await HoldAsync(_player, MAT_A, 3);
        await HoldAsync(_player, MAT_B);
        _player.RollInclusive = (min, _) => min;
        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        await StartTradeAsync();

        await ConfirmAsync(sword);

        (sword.ItemId, Total(MAT_A), _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0, 3u, 100_000u));
        Said().Should().Contain(x => x.Contains("durante uma troca"));
    }

    [Fact]
    public async Task Confirm_TradeStillBeingSaved_OrMaterialStillHeld_Refused()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        var a = await GiveCountAsync(MAT_A, 3); // as if it came from a trade still being written: marked
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (min, _) => min;
        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        _player.Bag.Mark(a);
        await ConfirmAsync(sword);
        sword.ItemId.Should().Be(REFINE_0);
        Said().Should().Contain(x => x.StartsWith("Faltam materiais", StringComparison.Ordinal));
        _player.Bag.Unmark(a);

        _player.PendingTrades = 1;
        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        RefineOffers().Should().ContainSingle(); // only the first offer: the second was refused
        Said().Should().Contain(x => x.Contains("ainda está a ser guardada"));
        _player.PendingTrades = 0;
    }

    [Fact]
    public async Task Confirm_NotEnoughYang_Refused_NothingChanges_OfferGone()
    {
        RefineSetup(gold: REFINE_COST - 1);
        var sword = await GiveCountAsync(REFINE_0, 1);
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (min, _) => min;
        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        await ConfirmAsync(sword);

        (sword.ItemId, Total(MAT_A), Total(MAT_B), _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0, 3u, 1u, REFINE_COST - 1));
        Said().Should().ContainSingle(x => x.Contains("yang suficiente"));
        _player.Refinement.IsOpen.Should().BeFalse();
    }

    [Fact]
    public async Task Confirm_MissingMaterials_Refused_SaysWhich()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        await GiveCountAsync(MAT_A, 2); // 3 needed
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (min, _) => min;
        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        await ConfirmAsync(sword);

        (sword.ItemId, Total(MAT_A), Total(MAT_B), _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0, 2u, 1u, 100_000u));
        Said().Should().ContainSingle(x => x.StartsWith("Faltam materiais: 1x", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Confirm_TheItemMovedAfterTheOffer_Refused()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (min, _) => min;
        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        _player.RemoveItem(sword);
        (await _player.Inventory.PlaceItemAsync(sword, 50)).Should().BeTrue();

        await ConfirmAsync(sword);

        (sword.ItemId, Total(MAT_A), _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0, 3u, 100_000u));
    }

    [Fact]
    public async Task Confirm_TheBlacksmithIsFarNow_ElseTheTypeDiffers_ElseTheNumbersChanged_Refused()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        await GiveCountAsync(MAT_A, 3);
        await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (min, _) => min;

        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        _smith.PositionX.Returns(ItemRefinement.MAX_DISTANCE + 500);
        await ConfirmAsync(sword);
        _smith.PositionX.Returns(100);

        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        await ConfirmAsync(sword, type: 2); // a blessing scroll's answer to a blacksmith's offer

        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        _services.GetRequiredService<RefineTables>().Rows = new Dictionary<ushort, RefineRow>
        {
            [REFINE_SET] = new(REFINE_COST * 2, 60, [new(MAT_A, 3), new(MAT_B, 1)]),
        };
        await ConfirmAsync(sword);

        (sword.ItemId, Total(MAT_A), _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0, 3u, 100_000u));
        Said().Should().Contain(x => x.Contains("longe demais")).And.Contain(x => x.Contains("não corresponde"))
            .And.Contain(x => x.Contains("valores da melhoria mudaram"));
    }

    [Fact]
    public async Task Confirm_Repeated_OnlyTheFirstCounts_AndWithoutOfferNothingHappens()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        await GiveCountAsync(MAT_A, 6);
        await GiveCountAsync(MAT_B, 2);
        _player.RollInclusive = (min, _) => min;
        await ConfirmAsync(sword); // no offer yet
        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        await Task.WhenAll(ConfirmAsync(sword), ConfirmAsync(sword), ConfirmAsync(sword));

        (sword.ItemId, Total(MAT_A), Total(MAT_B), _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0 + 1, 3u, 1u, 90_000u));
    }

    [Fact]
    public async Task Cancel_DropsTheOffer()
    {
        RefineSetup();
        var sword = await GiveCountAsync(REFINE_0, 1);
        _player.Refinement.OpenAtNpc(_player, _smith, sword);

        await RefineHandler.ExecuteAsync(new GamePacketContext<RefineRequest>(
            new RefineRequest { Position = RefineRequest.CANCEL, Type = RefineRequest.CANCEL }, _connection),
            TestContext.Current.CancellationToken);

        _player.Refinement.IsOpen.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)] // a failure destroys the item: its delete is refused
    [InlineData(true)] // a success changes the vnum: its update is refused
    public async Task Confirm_RefusedByTheDatabase_NothingChanges(bool success)
    {
        var failure = success ? FAIL_UPDATE : FAIL_DELETE;
        RefineSetup();
        var sword = await GiveAsync(REFINE_0, 7);
        var a = await GiveCountAsync(MAT_A, 4);
        var b = await GiveCountAsync(MAT_B, 1);
        _player.RollInclusive = (min, max) => success ? min : max;
        _player.Refinement.OpenAtNpc(_player, _smith, sword);
        (await DbGoldAsync()).Should().Be(100_000);
        await FailOnAsync(failure);

        await FluentActions.Awaiting(() => ConfirmAsync(sword)).Should().ThrowAsync<DeadLetterException>();

        (sword.ItemId, a.Count, b.Count, _player.GetPoint(EPoint.GOLD)).Should().Be((REFINE_0, (byte)4, (byte)1, 100_000u));
        _player.Inventory.GetItem((ushort)sword.Position).Should().BeSameAs(sword);
        await StopFailingAsync();
        (await RowAsync(sword)).ItemId.Should().Be(REFINE_0);
        (await RowAsync(a)).Count.Should().Be(4);
        (await RowExistsAsync(b)).Should().BeTrue();
        (await DbGoldNowAsync()).Should().Be(100_000);
        Said().Should().Contain(x => x.Contains("Nada foi cobrado"));
        _connection.Received().Close();
    }

    /// <summary>
    /// Property: for random sets of items, yang and rolls, after each refine (and after the database caught up) the
    /// bag, the yang and the database differ from before only by what the rules say: the cost, the materials, the
    /// scroll, and the item as its outcome says; a refusal changes nothing.
    /// </summary>
    [Fact]
    public async Task Property_NothingAppearsOrDisappearsWithoutTheRule()
    {
        RefineSetup();
        var step = Gen.Select(Gen.Int[0, 2], Gen.Int[0, 2], Gen.Int[0, 6], Gen.Int[0, 3], Gen.Int[0, 3],
            Gen.Int[1, 100], Gen.Bool, (kind, level, matA, matB, scrolls, roll, rich) =>
                (Kind: kind, Level: level, MatA: matA, MatB: matB, Scrolls: scrolls, Roll: roll, Rich: rich));
        await step.Array[1, 4].SampleAsync(async steps =>
        {
            foreach (var s in steps)
            {
                await SweepAsync();
                var scrollVnum = s.Kind switch { 1 => BLESSING, 2 => DESTROY_SCROLL, _ => 0u };
                var sword = await GiveCountAsync(REFINE_0 + (uint)s.Level, 1);
                var scroll = scrollVnum != 0 && s.Scrolls > 0 ? await GiveCountAsync(scrollVnum, (byte)s.Scrolls) : null;
                if (s.MatA > 0) await GiveCountAsync(MAT_A, (byte)s.MatA);
                if (s.MatB > 0) await GiveCountAsync(MAT_B, (byte)s.MatB);
                var gold = s.Rich ? 50_000u : REFINE_COST - 1;
                _player.SetPoint(EPoint.GOLD, gold);
                var before = (A: Total(MAT_A), B: Total(MAT_B), S: Total(scrollVnum), Level: sword.ItemId);
                _player.RollInclusive = (min, max) => min == 1 && max == 100 ? s.Roll : min;

                if (scrollVnum != 0 && scroll is null) // the scroll kind asked for but none given: a blacksmith refine
                {
                    scrollVnum = 0;
                }

                if (scroll is null) _player.Refinement.OpenAtNpc(_player, _smith, sword);
                else _player.Refinement.OpenWithScroll(_player, scroll, sword);
                await ConfirmAsync(sword, scroll is null ? (byte)0 : (byte)(s.Kind == 1 ? 2 : 3));

                var enough = s.Rich && s.MatA >= 3 && s.MatB >= 1;
                var success = s.Roll <= 60;
                var lowered = s.Level > 0;
                uint expectedGold = enough ? gold - REFINE_COST : gold;
                var expectedA = enough ? before.A - 3 : before.A;
                var expectedB = enough ? before.B - 1 : before.B;
                var expectedScroll = enough && scroll is not null ? before.S - 1 : before.S;
                var itemGone = enough && !success && (scroll is null || s.Kind == 2);
                var expectedLevel = !enough ? before.Level
                    : success ? before.Level + 1
                    : scroll is not null && s.Kind == 1 && lowered ? before.Level - 1
                    : before.Level;

                (Total(MAT_A), Total(MAT_B), Total(scrollVnum), _player.GetPoint(EPoint.GOLD))
                    .Should().Be((expectedA, expectedB, scrollVnum == 0 ? 0u : expectedScroll, expectedGold));
                if (scrollVnum == 0) expectedScroll = 0;
                if (itemGone)
                {
                    _player.Inventory.Items.Should().NotContain(x => ReferenceEquals(x, sword));
                }
                else
                {
                    sword.ItemId.Should().Be(expectedLevel);
                }

                await Queue.FlushAsync();
                var rows = _db.Items.AsNoTracking().Where(x => x.PlayerId == PLAYER_ID).ToList();
                rows.Where(x => x.ItemId == MAT_A).Sum(x => x.Count).Should().Be((int)expectedA);
                rows.Where(x => x.ItemId == MAT_B).Sum(x => x.Count).Should().Be((int)expectedB);
                (await DbGoldNowAsync()).Should().Be(expectedGold);
                rows.Any(x => x.Id == sword.Id).Should().Be(!itemGone);
            }
        }, iter: 25, threads: 1);
    }

    private async Task SweepAsync()
    {
        foreach (var item in _player.Inventory.Items.ToList())
        {
            await _player.DestroyItemAsync(item);
        }
    }
}
