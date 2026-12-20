using AwesomeAssertions;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game;

namespace Game.Tests;

/// <summary>F2-20: the start warns once per item proto with an element apply above the cap (spec section 1, risks)</summary>
public class ElementApplyCapTests
{
    [Fact]
    public void AboveTheCap_OneWarningPerProto_WithItsHighestElementApply()
    {
        var logger = new ListLogger<ItemManager>();
        ItemData[] items =
        [
            // two element applies above 20: one warning, with the higher one
            Proto(1001, (EApplyType.RESIST_FIRE, 25), (EApplyType.ATTACK_BONUS_ELEC, 30)),
            Proto(1002, (EApplyType.RESIST_FIRE, 20), (EApplyType.ATTACK_BONUS_DARK, 20)), // at the cap: fine
            Proto(1003, (EApplyType.ATTACK_BONUS_MONSTER, 55), (EApplyType.RESIST_MAGIC, 100)), // not elements
            Proto(1004, (EApplyType.RESIST_DARK, 21)),
            Proto(1005, (EApplyType.ATTACK_BONUS_FIRE, 21)),
        ];

        ItemManager.WarnElementAppliesAboveCap(logger, items, 20);

        logger.Messages.Should().SatisfyRespectively(
            x => x.Should().Contain("1001").And.Contain("ATTACK_BONUS_ELEC 30").And.Contain("cap 20"),
            x => x.Should().Contain("1004").And.Contain("RESIST_DARK 21"),
            x => x.Should().Contain("1005").And.Contain("ATTACK_BONUS_FIRE 21"));
    }

    [Theory]
    [InlineData(EApplyType.RESIST_FIRE)]
    [InlineData(EApplyType.RESIST_ELEC)]
    [InlineData(EApplyType.RESIST_WIND)]
    [InlineData(EApplyType.RESIST_ICE)]
    [InlineData(EApplyType.RESIST_EARTH)]
    [InlineData(EApplyType.RESIST_DARK)]
    [InlineData(EApplyType.ATTACK_BONUS_ELEC)]
    [InlineData(EApplyType.ATTACK_BONUS_FIRE)]
    [InlineData(EApplyType.ATTACK_BONUS_ICE)]
    [InlineData(EApplyType.ATTACK_BONUS_WIND)]
    [InlineData(EApplyType.ATTACK_BONUS_EARTH)]
    [InlineData(EApplyType.ATTACK_BONUS_DARK)]
    public void EachElementApply_IsChecked(EApplyType type)
    {
        var logger = new ListLogger<ItemManager>();

        ItemManager.WarnElementAppliesAboveCap(logger, [Proto(1, (type, 11))], 10);

        logger.Messages.Should().ContainSingle();
    }

    private static ItemData Proto(uint id, params (EApplyType Type, uint Value)[] applies) => new()
    {
        Id = id, Name = $"item {id}",
        Applies = [.. applies.Select(x => new ItemApplyData { Type = (byte)x.Type, Value = x.Value })],
    };
}
