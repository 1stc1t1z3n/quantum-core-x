using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace QuantumCore.Auth.Persistence.Entities;

/// <summary>
/// A one-time code the login server sent to the owner of an account (ADR-007): to confirm the email or to set a new password. Only a
/// hash is kept; a code lives a short time, serves once and gives up after a few wrong tries. Times are UTC.
/// </summary>
[Table("account_codes")]
public class AccountCode
{
    public const short ConfirmEmail = 1, ResetPassword = 2;

    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    public short Purpose { get; init; }
    [StringLength(64)] public required string CodeHash { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime ExpiresAt { get; init; }
    public short Attempts { get; set; }
    public DateTime? UsedAt { get; set; }

    internal static void Configure(EntityTypeBuilder<AccountCode> builder, DatabaseFacade database)
    {
        builder.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.AccountId, x.Purpose });
    }
}

/// <summary>An email waiting to go out: saved in the same unit as the change that asked for it, sent by a worker, erased once sent</summary>
[Table("email_outbox")]
public class EmailOutboxEntry
{
    public Guid Id { get; init; }
    [StringLength(100)] public required string Recipient { get; set; }
    [StringLength(200)] public required string Subject { get; set; }
    [StringLength(4000)] public required string Body { get; set; }
    public DateTime CreatedAt { get; init; }
    public DateTime NextAttemptAt { get; set; }
    public short Attempts { get; set; }
    public DateTime? SentAt { get; set; }
    /// <summary>When what it carries (a code) stops being worth sending; null when it never does</summary>
    public DateTime? ExpiresAt { get; init; }

    internal static void Configure(EntityTypeBuilder<EmailOutboxEntry> builder, DatabaseFacade database)
    {
        builder.HasIndex(x => x.NextAttemptAt);
    }
}

/// <summary>What was done to an account through the site (password changed or reset, email confirmed, deletion asked or given up), kept in the database. No address, no code</summary>
[Table("account_events")]
public class AccountEvent
{
    public Guid Id { get; init; }
    public Guid AccountId { get; init; }
    [StringLength(32)] public required string Kind { get; init; }
    public DateTime At { get; init; }

    internal static void Configure(EntityTypeBuilder<AccountEvent> builder, DatabaseFacade database)
    {
        builder.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).IsRequired().OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.AccountId, x.At });
    }
}

/// <summary>
/// A request for a forgotten password, as the site made it: only the identifier it was given. What follows (finding the account, the caps, the
/// code, the email) happens after the answer, in the worker, so the answer and the work of the request are the same for any name.
/// </summary>
[Table("password_reset_requests")]
public class PasswordResetRequest
{
    public Guid Id { get; init; }
    [StringLength(100)] public required string Identifier { get; init; }
    [StringLength(2)] public required string Language { get; init; }
    public DateTime CreatedAt { get; init; }

    internal static void Configure(EntityTypeBuilder<PasswordResetRequest> builder, DatabaseFacade database)
    {
        builder.HasIndex(x => x.CreatedAt);
    }
}
