using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore.Infrastructure;
using QuantumCore.API;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Auth.Persistence.Entities;

/// <summary>
/// A sanction on an account (S2-50). Only added to: lifting one fills the revocation, nothing is deleted.
/// Times are UTC.
/// </summary>
[Table("account_sanctions")]
public class AccountSanction
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public SanctionKind Kind { get; init; }
    [StringLength(255)] public required string Reason { get; init; }
    [StringLength(64)] public required string Author { get; init; }
    public DateTime StartsAt { get; init; }

    /// <summary>null: until it is lifted</summary>
    public DateTime? EndsAt { get; init; }

    public DateTime? RevokedAt { get; set; }
    [StringLength(64)] public string? RevokedBy { get; set; }
    [StringLength(255)] public string? RevokeReason { get; set; }

    /// <summary>The management command that gave it (ADR-007), so the same command never gives it twice; null for the others</summary>
    public Guid? CommandId { get; init; }

    /// <summary>The management command that lifted it, same reason</summary>
    public Guid? RevokeCommandId { get; set; }

    public Account Account { get; init; } = null!;

    internal static void Configure(EntityTypeBuilder<AccountSanction> builder, DatabaseFacade database)
    {
        builder.HasOne(x => x.Account).WithMany().HasForeignKey(x => x.AccountId).IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.AccountId);
        builder.HasIndex(x => x.CommandId).IsUnique();
        builder.HasIndex(x => x.RevokeCommandId).IsUnique();
        builder.Property(x => x.Kind).HasConversion<short>();
    }
}
