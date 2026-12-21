using AwesomeAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.Game.World;
using Xunit;

namespace Game.Tests;

/// <summary>The price of a stack at an NPC shop, from the item data</summary>
public class ShopPriceTests
{
    private const uint ITEM = 27101;
    private const uint PER_1GOLD = 1 << 3;

    [Theory]
    [InlineData(480u, 0u, 1, 480)]
    [InlineData(480u, 0u, 200, 96_000)]
    [InlineData(4_000_000_000u, 0u, 200, 800_000_000_000)] // no wrap around
    [InlineData(20u, PER_1GOLD, 200, 10)] // 20 units for 1 gold
    [InlineData(20u, PER_1GOLD, 1, 1)]
    [InlineData(0u, PER_1GOLD, 200, 200)]
    public void StackPrice_CountsEveryUnit(uint price, uint flags, byte count, long expected) =>
        Shop.StackPrice(new ItemData { BuyPrice = price, Flags = flags }, count).Should().Be(expected);

    [Fact]
    public void AddItem_WithoutAPrice_TakesTheOneOfTheWholeStack()
    {
        var shop = ShopWith(new ItemData { Id = ITEM, Size = 1, BuyPrice = 480, SellPrice = 480 });

        shop.AddItem(ITEM, 200);

        shop.Items.Should().ContainSingle().Which.Price.Should().Be(96_000);
    }

    [Theory]
    [InlineData(10u, 1_000u)]
    [InlineData(5u, 29u)] // only seen over a whole stack
    [InlineData(9u, 49u)]
    [InlineData(0u, 100u)] // no price
    [InlineData(3_000_000_000u, 0u)] // more than a player can hold
    public void AddItem_WithAPriceThatCannotBeRight_IsLeftOut(uint buy, uint sell)
    {
        var shop = ShopWith(new ItemData { Id = ITEM, Size = 1, BuyPrice = buy, SellPrice = sell });

        shop.AddItem(ITEM, 1);

        shop.Items.Should().BeEmpty();
    }

    [Fact]
    public void AddItem_FreeAndWorthNothing_IsForSale()
    {
        var shop = ShopWith(new ItemData { Id = ITEM, Size = 1 });

        shop.AddItem(ITEM, 1);

        shop.Items.Should().ContainSingle().Which.Price.Should().Be(0);
    }

    private static Shop ShopWith(ItemData item)
    {
        var items = Substitute.For<IItemManager>();
        items.GetItem(ITEM).Returns(item);
        return new Shop(items, NullLogger.Instance);
    }
}
