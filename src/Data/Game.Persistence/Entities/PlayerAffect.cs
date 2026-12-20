using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

/// <summary>
/// A timed or lasting effect on a player (the original's affect table), kept across a relog. Written through the
/// write-behind queue (<see cref="WriteBehindQueue.SaveAffects"/>); one per type and apply, as in the game.
/// </summary>
public class PlayerAffect
{
    public uint PlayerId { get; set; }
    public Player Player { get; set; } = null!;
    public uint Type { get; set; }
    public byte ApplyOn { get; set; }
    public int Value { get; set; }
    public uint Flag { get; set; }

    /// <summary>Seconds left, counted while online as in the original; 0 for none (lasts until removed)</summary>
    public int Duration { get; set; }

    public int SpCost { get; set; }

    internal static void Configure(EntityTypeBuilder<PlayerAffect> builder, DatabaseFacade database)
    {
        builder.HasKey(x => new { x.PlayerId, x.Type, x.ApplyOn });
    }
}
