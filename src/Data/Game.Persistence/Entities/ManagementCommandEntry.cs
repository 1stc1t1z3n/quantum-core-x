using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Game.Persistence.Entities;

/// <summary>
/// A command of the management API (ADR-007): its id, what it asked, who asked and how far it got. It is the receipt and also
/// the record that every command received leaves. Kept 90 days at least. Times are UTC.
/// </summary>
[Table("management_commands")]
public class ManagementCommandEntry
{
    public Guid Id { get; init; }

    /// <summary>SHA-256 of the request without expiry and audit line: what makes a repeat "the same"</summary>
    [StringLength(64)] public required string ContentHash { get; init; }

    [StringLength(32)] public required string Type { get; init; }
    [StringLength(64)] public required string AuthorId { get; init; }
    [StringLength(64)] public required string AuthorName { get; init; }
    [StringLength(64)] public required string Permission { get; init; }
    [StringLength(500)] public required string Reason { get; init; }
    public int? Channel { get; init; }
    public DateTime ExpiresAt { get; init; }
    public long AuditSeq { get; init; }
    [StringLength(128)] public required string AuditHash { get; init; }

    /// <summary>The instance of the game server that took the command (realm and channel): after a restart each one only recovers its own</summary>
    [StringLength(64)] public required string Owner { get; init; }

    /// <summary>1 accepted, 2 applied, 3 refused (the numbers of the API's state)</summary>
    public short State { get; set; }

    [StringLength(300)] public string? Detail { get; set; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; set; }

    internal static void Configure(EntityTypeBuilder<ManagementCommandEntry> builder, DatabaseFacade database)
    {
        builder.HasIndex(x => x.CreatedAt);
        builder.HasIndex(x => new { x.State, x.Owner });
        builder.HasIndex(x => new { x.AuthorId, x.Type, x.CreatedAt });
    }
}
