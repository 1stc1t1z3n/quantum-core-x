using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

public class Item
{
    public required Guid Id { get; init; }
    public required uint PlayerId { get; init; }
    public required uint ItemId { get; init; }
    public required byte Window { get; init; }
    public required uint Position { get; init; }
    public required byte Count { get; init; }
    // Flat columns, as the original item table: queryable, and the same on the three providers
    public int Socket0 { get; init; }
    public int Socket1 { get; init; }
    public int Socket2 { get; init; }
    public byte AttrType0 { get; init; }
    public short AttrValue0 { get; init; }
    public byte AttrType1 { get; init; }
    public short AttrValue1 { get; init; }
    public byte AttrType2 { get; init; }
    public short AttrValue2 { get; init; }
    public byte AttrType3 { get; init; }
    public short AttrValue3 { get; init; }
    public byte AttrType4 { get; init; }
    public short AttrValue4 { get; init; }
    public byte AttrType5 { get; init; }
    public short AttrValue5 { get; init; }
    public byte AttrType6 { get; init; }
    public short AttrValue6 { get; init; }
    public required DateTime CreatedAt { get; init; }
    public required DateTime UpdatedAt { get; init; }

    public Player Player { get; set; } = null!;

    internal static void Configure(EntityTypeBuilder<Item> builder, DatabaseFacade database)
    {
        if (database.IsSqlite() || database.IsNpgsql())
        {
            builder.Property(x => x.CreatedAt).HasDefaultValueSql("current_timestamp");
            builder.Property(x => x.UpdatedAt).HasDefaultValueSql("current_timestamp");
        }
        else if (database.IsMySql())
        {
            builder.Property(x => x.CreatedAt).HasDefaultValueSql("(CAST(CURRENT_TIMESTAMP AS DATETIME(6)))");
            builder.Property(x => x.UpdatedAt).HasDefaultValueSql("(CAST(CURRENT_TIMESTAMP AS DATETIME(6)))");
        }

        if (database.IsNpgsql())
        {
            builder.Property(x => x.Id).ValueGeneratedOnAdd().HasDefaultValueSql("gen_random_uuid()");
        }
    }
}