using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.API.Core.Models;

public class ItemInstance
{
    /// <summary>Sockets per item, as the client's ITEM_SOCKET_SLOT_MAX_NUM</summary>
    public const int SOCKET_COUNT = 3;

    /// <summary>Bonuses per item, as the client's ITEM_ATTRIBUTE_SLOT_MAX_NUM</summary>
    public const int ATTRIBUTE_COUNT = 7;

    public Guid Id { get; set; }
    public uint PlayerId { get; set; }
    public uint ItemId { get; set; }
    public WindowType Window { get; set; }
    public uint Position { get; set; }
    public byte Count { get; set; }

    /// <summary>Only in memory: the stack this item was split from when it was dropped in part (for the movement log)</summary>
    public Guid SplitFrom { get; set; }

#pragma warning disable CA1819 // do not return arrays - fixed slots, as the item packets
    /// <summary>Always <see cref="SOCKET_COUNT"/> long</summary>
    public int[] Sockets { get; set; } = new int[SOCKET_COUNT];

    /// <summary>Always <see cref="ATTRIBUTE_COUNT"/> long; an empty slot is type 0</summary>
    public ItemAttribute[] Attributes { get; set; } = new ItemAttribute[ATTRIBUTE_COUNT];
#pragma warning restore CA1819
}

/// <summary>One bonus of an item (the client's TPlayerItemAttribute)</summary>
public readonly record struct ItemAttribute(byte Type, short Value);
