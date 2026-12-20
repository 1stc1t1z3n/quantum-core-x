using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

/// <summary>
/// An affect that survives warp and relogin (the original keeps them in its <c>affect</c> table).
/// </summary>
public class PlayerAffect
{
    public uint PlayerId { get; set; }
    public Player Player { get; set; } = null!;
    public uint Type { get; set; }
    public byte ApplyOn { get; set; }
    public int Value { get; set; }
    public uint Flag { get; set; }

    /// <summary>Seconds left when saved; -1 = no end.</summary>
    public int Duration { get; set; }

    public int SpCost { get; set; }

    internal static void Configure(EntityTypeBuilder<PlayerAffect> builder, DatabaseFacade database)
    {
        builder.HasKey(x => new { x.PlayerId, x.Type, x.ApplyOn });
    }
}
