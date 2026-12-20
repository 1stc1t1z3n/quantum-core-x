using AwesomeAssertions;
using NSubstitute;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types.Items;
using QuantumCore.Game.PlayerUtils;

namespace Game.Tests;

/// <summary>
/// F2-17: where a metin stone goes, as the original (char_item.cpp UseItemEx ITEM_METIN): weapon stones in weapons,
/// body stones only in body armour, one stone of each kind (value 5), the first open socket (1 or 2) whose value is
/// at least the stone's value 2.
/// </summary>
public class MetinStoneTests
{
    private const uint SWORD = 10, BODY = 11010, HELMET = 12010, POTION = 27001;
    private const uint PIERCE = 28030, PIERCE_OTHER = 28031, HEAVY = 28040, BODY_STONE = 28130;

    private static readonly Dictionary<uint, ItemData> Protos = new()
    {
        [SWORD] = new ItemData { Id = SWORD, Type = (byte)EItemType.WEAPON, WearFlags = (uint)EWearFlags.WEAPON },
        [BODY] = new ItemData { Id = BODY, Type = (byte)EItemType.ARMOR, WearFlags = (uint)EWearFlags.BODY },
        [HELMET] = new ItemData { Id = HELMET, Type = (byte)EItemType.ARMOR, WearFlags = (uint)EWearFlags.HEAD },
        [POTION] = new ItemData { Id = POTION, Type = (byte)EItemType.USE },
        [PIERCE] = Stone(PIERCE, EWearFlags.WEAPON, kind: 3, socket: 1),
        [PIERCE_OTHER] = Stone(PIERCE_OTHER, EWearFlags.WEAPON, kind: 3, socket: 1), // same kind, other grade
        [HEAVY] = Stone(HEAVY, EWearFlags.WEAPON, kind: 4, socket: 2), // needs a socket of value 2
        [BODY_STONE] = Stone(BODY_STONE, EWearFlags.BODY, kind: 5, socket: 1),
    };

    private readonly IItemManager _items = Substitute.For<IItemManager>();

    public MetinStoneTests() =>
        _items.GetItem(Arg.Any<uint>()).Returns(call => Protos.GetValueOrDefault(call.Arg<uint>()));

    private static ItemData Stone(uint id, EWearFlags wear, int kind, int socket) => new()
    {
        Id = id, Type = (byte)EItemType.METIN, WearFlags = (uint)wear, Values = [0, 0, socket, 0, 0, kind],
    };

    public static TheoryData<uint, uint, int[], int?> Cases => new()
    {
        { PIERCE, SWORD, [1, 1, 0], 0 }, // the first open socket
        { PIERCE, SWORD, [0, 0, 0], null }, // no socket
        { PIERCE, SWORD, [(int)HEAVY, 1, 0], 1 }, // another kind is in already
        { PIERCE, SWORD, [(int)PIERCE_OTHER, 1, 0], null }, // the same kind is in already
        { PIERCE, SWORD, [28960, 1, 0], 1 }, // a broken stone is no kind
        { HEAVY, SWORD, [1, 2, 0], 1 }, // value 2 needs a socket of value 2
        { HEAVY, SWORD, [1, 1, 1], null },
        { PIERCE, BODY, [1, 0, 0], null }, // a weapon stone is not for armour
        { BODY_STONE, BODY, [1, 0, 0], 0 },
        { BODY_STONE, HELMET, [1, 0, 0], null }, // only the body armour
        { BODY_STONE, SWORD, [1, 0, 0], null },
        { PIERCE, POTION, [1, 0, 0], null }, // neither weapon nor armour
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void FreeSocket_AsTheOriginal(uint stone, uint target, int[] sockets, int? expected)
    {
        var item = new ItemInstance { ItemId = target, Count = 1, Sockets = sockets };

        var socket = MetinStones.FreeSocket(_items, Protos[stone], item, Protos[target], out var refusal);

        socket.Should().Be(expected);
        (refusal is null).Should().Be(expected is not null);
    }
}
