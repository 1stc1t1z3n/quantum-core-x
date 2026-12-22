using Microsoft.EntityFrameworkCore;
using QuantumCore.API;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Services;

/// <summary>Who may sanction whom was refused: the author is the account itself, or has as much permission as the target or more</summary>
public sealed class SanctionNotAllowedException(string message) : InvalidOperationException(message);

/// <summary>
/// The way the game gives and lifts sanctions: the rule "not your own account, nor one with the same permissions or
/// more than yours" lives here and not in the commands. The permissions are in the game's database and the sanctions in
/// the auth server's, so this is the one place that sees both: the commands, and any other code of the game that
/// sanctions, go through it (the auth server trusts the game's credential and does not repeat it). Fails closed: an author
/// without an account, or a rank that cannot be read, is refused.
/// Rank: 2 for the Operator group, 1 for any other permission group, 0 for none (the highest of the account's characters).
/// </summary>
public sealed class RankedSanctions(ISanctionService sanctions, GameDbContext db)
{
    public const int Operator = 2, Group = 1, None = 0;

    public async Task<int> RankOfAsync(Guid accountId, CancellationToken token = default)
    {
        var groups = await db.PermissionUsers.AsNoTracking().Where(x => x.Player.AccountId == accountId)
            .Select(x => x.GroupId).ToListAsync(token);
        return groups.Contains(PermGroup.OperatorGroup) ? Operator : groups.Count > 0 ? Group : None;
    }

    private async Task CheckAsync(Guid? authorAccountId, Guid targetAccountId, CancellationToken token)
    {
        if (authorAccountId is not { } author || author == Guid.Empty)
            throw new SanctionNotAllowedException("The author has no account");
        if (author == targetAccountId) throw new SanctionNotAllowedException("Not your own account");
        if (await RankOfAsync(author, token) <= await RankOfAsync(targetAccountId, token))
            throw new SanctionNotAllowedException("The account has the same permissions as you, or more");
    }

    public async Task<SanctionData> ApplyAsync(Guid? authorAccountId, string authorName, Guid accountId,
        SanctionKind kind, string reason, DateTime? endsAt = null, CancellationToken token = default)
    {
        await CheckAsync(authorAccountId, accountId, token);
        return await sanctions.ApplyAsync(accountId, kind, reason, authorName, endsAt, token: token);
    }

    public async Task<int> LiftAllAsync(Guid? authorAccountId, string authorName, Guid accountId, string? reason = null,
        SanctionKind? kind = null, CancellationToken token = default)
    {
        await CheckAsync(authorAccountId, accountId, token);
        return await sanctions.LiftAllAsync(accountId, authorName, reason, kind, token);
    }

    public Task<Guid?> FindAccountAsync(string username, CancellationToken token = default) =>
        sanctions.FindAccountAsync(username, token);
}
