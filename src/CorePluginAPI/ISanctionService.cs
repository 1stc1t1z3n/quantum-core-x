namespace QuantumCore.API;

public enum SanctionKind : short
{
    NONE = 0,

    /// <summary>The account cannot log in for a while (or until it is lifted)</summary>
    SUSPEND = 1,

    /// <summary>The account cannot log in until it is lifted</summary>
    BAN = 2,

    /// <summary>The account can play but not write in the chat</summary>
    MUTE = 3,
}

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
/// management API all go through it. The auth server owns the data: it is this interface in process (single host and
/// the auth server itself) and an HTTP call with the service credential from a game server on its own. A sanction is
/// written first; only then is the session of the account dropped in every core (suspend and ban) or the chat told
/// (mute). Sanctions are never deleted. A call throws when the service cannot be reached: the caller decides what that
/// means (the login refuses; the chat keeps the last mute it knew).
/// </summary>
public interface ISanctionService
{
    /// <summary>
    /// Writes the sanction, then drops the session of the account in every core (suspend and ban). If the write
    /// fails the exception comes out and nobody is dropped. <paramref name="endsAt"/> null lasts until it is lifted.
    /// Who may sanction whom (the permissions are in the game) is not decided here: see the game's RankedSanctions.
    /// </summary>
    /// <param name="commandId">The management command that asks for it (ADR-007): the same id never gives a second sanction, it returns the first</param>
    Task<SanctionData> ApplyAsync(Guid accountId, SanctionKind kind, string reason, string author,
        DateTime? endsAt = null, Guid? commandId = null, CancellationToken token = default);

    /// <summary>Lifts one sanction; false when it does not exist or is already lifted</summary>
    /// <param name="commandId">The management command that asks for it: repeating it with the same id answers true again</param>
    Task<bool> LiftAsync(Guid sanctionId, string author, string? reason = null, Guid? commandId = null,
        CancellationToken token = default);

    /// <summary>The sanction that a management command gave or lifted, or null if the command left no trace (it never got there)</summary>
    Task<SanctionData?> FindByCommandAsync(Guid commandId, CancellationToken token = default);

    /// <summary>Lifts every sanction of the account that is in force now (of <paramref name="kind"/>, or all kinds); returns how many</summary>
    Task<int> LiftAllAsync(Guid accountId, string author, string? reason = null, SanctionKind? kind = null,
        CancellationToken token = default);

    /// <summary>The sanction that keeps the account from logging in now (a ban before a suspension), or null</summary>
    Task<SanctionData?> GetLoginBlockAsync(Guid accountId, CancellationToken token = default);

    /// <summary>The mute in force now, or null</summary>
    Task<SanctionData?> GetMuteAsync(Guid accountId, CancellationToken token = default);

    /// <summary>Of these accounts, the ones with a suspension or ban in force now: one query, for the check of the open sessions</summary>
    Task<IReadOnlyList<Guid>> BlockedAmongAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken token = default);

    /// <summary>Every sanction of the account, newest first, lifted ones included</summary>
    Task<IReadOnlyList<SanctionData>> HistoryAsync(Guid accountId, CancellationToken token = default);

    /// <summary>The id of the account with this user name, or null</summary>
    Task<Guid?> FindAccountAsync(string username, CancellationToken token = default);
}
