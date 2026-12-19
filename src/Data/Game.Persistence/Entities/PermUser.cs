using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

public class PermUser
{
    /// <summary>The seeded character "Admin" (account admin/admin) that the migrations put in the Operator group</summary>
    public const uint SeedOperatorPlayerId = 1;

    public required Guid GroupId { get; init; }
    public required uint PlayerId { get; init; }

    public PermGroup Group { get; set; } = null!;
    public Player Player { get; set; } = null!;

    internal static void Configure(EntityTypeBuilder<PermUser> builder, DatabaseFacade database)
    {
        builder.HasKey(x => new { x.GroupId, x.PlayerId });
        builder.HasData([
            new PermUser
            {
                PlayerId = SeedOperatorPlayerId,
                GroupId = PermGroup.OperatorGroup
            }
        ]);
    }
}