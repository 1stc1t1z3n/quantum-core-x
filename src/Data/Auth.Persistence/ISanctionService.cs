namespace QuantumCore.Auth.Persistence;

/// <summary>A sanction as the service gives it out; times are UTC</summary>
public sealed record SanctionData(
    Guid Id,
    Guid AccountId,
    SanctionKind Kind,
    string Reason,
    string Author,
    DateTime StartsAt,
    DateTime? EndsAt,
    DateTime? RevokedAt,
    string? RevokedBy,
    string? RevokeReason);

/// <summary>
/// The one place that gives, lifts and reads the sanctions of accounts (S2-50): the login, the GM commands and a
/// management API all go through it. A sanction is written first; only then is the session of the account dropped
/// in every core (suspend and ban) or the chat told (mute). Sanctions are never deleted.
/// </summary>
public interface ISanctionService
{
    /// <summary>
    /// Writes the sanction, then drops the session of the account in every core (suspend and ban). If the write
    /// fails the exception comes out and nobody is dropped. <paramref name="endsAt"/> null lasts until it is lifted.
    /// </summary>
    Task<SanctionData> ApplyAsync(Guid accountId, SanctionKind kind, string reason, string author,
        DateTime? endsAt = null, CancellationToken token = default);

    /// <summary>Lifts one sanction; false when it does not exist or is already lifted</summary>
    Task<bool> LiftAsync(Guid sanctionId, string author, string? reason = null, CancellationToken token = default);

    /// <summary>Lifts every sanction of the account that is in force now (of <paramref name="kind"/>, or all kinds); returns how many</summary>
    Task<int> LiftAllAsync(Guid accountId, string author, string? reason = null, SanctionKind? kind = null,
        CancellationToken token = default);

    /// <summary>The sanction that keeps the account from logging in now (a ban before a suspension), or null</summary>
    Task<SanctionData?> GetLoginBlockAsync(Guid accountId, CancellationToken token = default);

    /// <summary>The mute in force now, or null</summary>
    Task<SanctionData?> GetMuteAsync(Guid accountId, CancellationToken token = default);

    /// <summary>Every sanction of the account, newest first, lifted ones included</summary>
    Task<IReadOnlyList<SanctionData>> HistoryAsync(Guid accountId, CancellationToken token = default);
}
