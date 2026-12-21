using Microsoft.EntityFrameworkCore;
using QuantumCore.API;
using QuantumCore.Auth.Persistence;

namespace QuantumCore.Auth;

/// <summary>Failed attempts at a delete code, per account; the code has few digits, so the attempts are limited here</summary>
public sealed class DeleteCodeAttempts(TimeProvider clock)
{
    public const int MaxFailures = 5;
    public const int MaxAccounts = 100_000;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly Dictionary<Guid, (int Count, DateTimeOffset Start)> _accounts = [];
    private DateTimeOffset _lastSweep;

    /// <summary>Counts an attempt (a failure until <see cref="Succeeded"/>); false if the account is over the limit</summary>
    public bool TryBegin(Guid account)
    {
        var now = clock.GetUtcNow();
        lock (_accounts)
        {
            if (!_accounts.TryGetValue(account, out var entry) || now - entry.Start >= Window)
            {
                if (_accounts.Count >= MaxAccounts)
                {
                    // the table is swept once a second at most: a flood of attempts does not make each one walk it
                    if (now - _lastSweep >= TimeSpan.FromSeconds(1))
                    {
                        _lastSweep = now;
                        foreach (var key in _accounts.Where(x => now - x.Value.Start >= Window).Select(x => x.Key).ToList())
                            _accounts.Remove(key);
                    }

                    if (_accounts.Count >= MaxAccounts) return false;
                }

                entry = (0, now);
            }

            entry.Count++;
            _accounts[account] = entry;
            return entry.Count <= MaxFailures;
        }
    }

    public void Succeeded(Guid account)
    {
        lock (_accounts) _accounts.Remove(account);
    }
}

/// <summary>Checks a delete code against the account's: constant time, limited attempts, the same answer for every no</summary>
public sealed class DeleteCodeVerifier(AuthDbContext db, DeleteCodeAttempts attempts) : IDeleteCodeChecker
{
    public async Task<bool> MatchesAsync(Guid accountId, string code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        var stored = await db.Accounts.Where(x => x.Id == accountId).Select(x => x.DeleteCode)
            .FirstOrDefaultAsync(cancellationToken);
        // an account that does not exist is compared with an empty code all the same, and is not counted (the table
        // would grow with made-up accounts)
        // an account without a code (null, empty, only spaces) is never matched, and costs no attempt
        if (string.IsNullOrWhiteSpace(stored)) return false;
        if (!attempts.TryBegin(accountId)) return false;
        var match = ServiceCredential.Equal(stored, code);
        if (match) attempts.Succeeded(accountId);
        return match;
    }
}
