using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

/// <summary>
/// One line of the item movement log: an item (or a total of consumables) was created, destroyed or changed hands.
/// Only ever added, in the transaction of the change itself. No foreign keys: a deleted item or character keeps its
/// lines. <c>FromPlayerId</c> null: from the ground or from nothing; <c>ToPlayerId</c> null: to the ground or gone.
/// A total (<see cref="Events"/> above 1, or reason Used) has an empty <c>ItemId</c>.
/// </summary>
public class ItemMovement
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public short Reason { get; set; }
    public Guid OperationId { get; set; }
    public Guid ItemId { get; set; }
    public uint Vnum { get; set; }

    /// <summary>The vnum before, when the item was changed into another</summary>
    public uint? PreviousVnum { get; set; }

    public int Count { get; set; }
    public int Events { get; set; } = 1;
    public uint? FromPlayerId { get; set; }
    public uint? ToPlayerId { get; set; }

    /// <summary>The item this one was split from (a stack dropped in part: the part on the ground gets its own id)</summary>
    public Guid? RelatedItemId { get; set; }

    internal static void Configure(EntityTypeBuilder<ItemMovement> builder, DatabaseFacade database)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        builder.HasIndex(x => new { x.ItemId, x.Id });
        builder.HasIndex(x => new { x.FromPlayerId, x.At });
        builder.HasIndex(x => new { x.ToPlayerId, x.At });
        builder.HasIndex(x => x.OperationId);
    }
}

/// <summary>One line of the yang log: the yang of a player changed by <see cref="Delta"/> and was <see cref="BalanceAfter"/></summary>
public class YangMovement
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public short Reason { get; set; }
    public Guid OperationId { get; set; }
    public uint PlayerId { get; set; }
    public long Delta { get; set; }
    public long BalanceAfter { get; set; }
    public int Events { get; set; } = 1;

    internal static void Configure(EntityTypeBuilder<YangMovement> builder, DatabaseFacade database)
    {
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedOnAdd();
        builder.HasIndex(x => new { x.PlayerId, x.At });
        builder.HasIndex(x => x.OperationId);
    }
}
