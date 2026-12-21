using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

/// <summary>One command a player with permissions used (S2-49). Only added to; times are UTC.</summary>
[Table("gm_command_log")]
public class GmCommandLogEntry
{
    public long Id { get; init; }
    public DateTime OccurredAt { get; init; }

    /// <summary>The account of the player who typed it (0 when the player has none)</summary>
    public Guid AccountId { get; init; }

    public uint PlayerId { get; init; }
    [StringLength(64)] public required string PlayerName { get; init; }
    [StringLength(64)] public required string Command { get; init; }

    /// <summary>The arguments as typed, with the sensitive ones replaced by <c>***</c></summary>
    [StringLength(512)] public required string Arguments { get; init; }

    [StringLength(64)] public string? Target { get; init; }
    public GmCommandResult Result { get; init; }

    /// <summary>Why it was refused or what failed (a type name, never a message with data)</summary>
    [StringLength(255)] public string? Detail { get; init; }

    internal static void Configure(EntityTypeBuilder<GmCommandLogEntry> builder, DatabaseFacade database)
    {
        builder.Property<GmCommandResult>("Result").HasConversion<short>();
        builder.HasIndex(x => x.OccurredAt);
        builder.HasIndex(x => x.PlayerId);
    }
}
