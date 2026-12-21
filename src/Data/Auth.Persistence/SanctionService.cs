using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using QuantumCore.API;
using QuantumCore.Auth.Persistence.Entities;

namespace QuantumCore.Auth.Persistence;

public class SanctionService : ISanctionService
{
    /// <summary>The message that closes the connections of an account in every core (already used by the login)</summary>
    public const string DropConnectionMessage = "account:drop-connection";

    /// <summary>The mute of an account changed: the cores that have its connection read it again</summary>
    public const string MuteChangedMessage = "account:mute-changed";

    private readonly AuthDbContext _db;
    private readonly ICacheManager _cache;
    private readonly TimeProvider _time;
    private readonly ILogger<SanctionService> _logger;

    public SanctionService(AuthDbContext db, ICacheManager cache, TimeProvider time, ILogger<SanctionService> logger)
    {
        _db = db;
        _cache = cache;
        _time = time;
        _logger = logger;
    }

    public async Task<SanctionData> ApplyAsync(Guid accountId, SanctionKind kind, string reason, string author,
        DateTime? endsAt = null, Guid? commandId = null, CancellationToken token = default)
    {
        if (commandId is { } again && await _db.AccountSanctions.AsNoTracking().FirstOrDefaultAsync(x => x.CommandId == again, token) is { } first)
        {
            return ToData(first);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        ArgumentException.ThrowIfNullOrWhiteSpace(author);
        if (kind == SanctionKind.NONE || !Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        var now = Utc(_time.GetUtcNow().UtcDateTime);
        if (endsAt is { } end && Utc(end) <= now)
        {
            throw new ArgumentOutOfRangeException(nameof(endsAt), "A sanction must end after it starts");
        }

        if (!await _db.Accounts.AsNoTracking().AnyAsync(a => a.Id == accountId, token)) throw new KeyNotFoundException("The account does not exist");
        var entity = new AccountSanction
        {
            Id = Guid.NewGuid(),
            AccountId = accountId,
            Kind = kind,
            Reason = Trim(reason, 255),
            Author = Trim(author, 64),
            StartsAt = now,
            EndsAt = endsAt is { } e ? Utc(e) : null,
            CommandId = commandId,
        };
        _db.AccountSanctions.Add(entity);
        try
        {
            await _db.SaveChangesAsync(token); // written (and committed) before anybody is dropped
        }
        catch (DbUpdateException) when (commandId is { } raced)
        {
            // the same command arrived twice at once: the unique column let one in
            _db.Entry(entity).State = EntityState.Detached;
            var winner = await _db.AccountSanctions.AsNoTracking().FirstOrDefaultAsync(x => x.CommandId == raced, token);
            return winner is null ? throw new InvalidOperationException("The sanction was not written") : ToData(winner);
        }

        await AnnounceAsync(accountId, kind);
        return ToData(entity);
    }

    public async Task<bool> LiftAsync(Guid sanctionId, string author, string? reason = null,
        Guid? commandId = null, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(author);
        if (commandId is { } again && await _db.AccountSanctions.AsNoTracking().AnyAsync(x => x.RevokeCommandId == again, token)) return true;
        var now = Utc(_time.GetUtcNow().UtcDateTime);
        var entity = await _db.AccountSanctions.FirstOrDefaultAsync(x => x.Id == sanctionId, token);
        if (entity is null || entity.RevokedAt is not null) return false;
        entity.RevokedAt = now;
        entity.RevokedBy = Trim(author, 64);
        entity.RevokeReason = reason is null ? null : Trim(reason, 255);
        entity.RevokeCommandId = commandId;
        await _db.SaveChangesAsync(token);
        if (entity.Kind == SanctionKind.MUTE) await AnnounceAsync(entity.AccountId, entity.Kind);
        return true;
    }

    public async Task<SanctionData?> FindByCommandAsync(Guid commandId, CancellationToken token = default)
    {
        var found = await _db.AccountSanctions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.CommandId == commandId || x.RevokeCommandId == commandId, token);
        return found is null ? null : ToData(found);
    }

    public async Task<int> LiftAllAsync(Guid accountId, string author, string? reason = null,
        SanctionKind? kind = null, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(author);
        var now = Utc(_time.GetUtcNow().UtcDateTime);
        var open = await _db.AccountSanctions.Where(x => x.AccountId == accountId && x.RevokedAt == null)
            .ToListAsync(token);
        var inForce = open.Where(x => IsInForce(x, now) && (kind is null || x.Kind == kind)).ToList();
        foreach (var sanction in inForce)
        {
            sanction.RevokedAt = now;
            sanction.RevokedBy = Trim(author, 64);
            sanction.RevokeReason = reason is null ? null : Trim(reason, 255);
        }

        if (inForce.Count == 0) return 0;
        await _db.SaveChangesAsync(token);
        if (inForce.Any(x => x.Kind == SanctionKind.MUTE)) await AnnounceAsync(accountId, SanctionKind.MUTE);
        return inForce.Count;
    }

    public async Task<SanctionData?> GetLoginBlockAsync(Guid accountId, CancellationToken token = default)
    {
        var now = Utc(_time.GetUtcNow().UtcDateTime);
        var open = await OpenAsync(accountId, token);
        return open.Where(x => x.Kind != SanctionKind.MUTE && IsInForce(x, now))
            .OrderByDescending(x => x.Kind == SanctionKind.BAN).ThenBy(x => x.EndsAt is null ? 0 : 1)
            .ThenByDescending(x => x.EndsAt).Select(ToData).FirstOrDefault();
    }

    public async Task<SanctionData?> GetMuteAsync(Guid accountId, CancellationToken token = default)
    {
        var now = Utc(_time.GetUtcNow().UtcDateTime);
        var open = await OpenAsync(accountId, token);
        return open.Where(x => x.Kind == SanctionKind.MUTE && IsInForce(x, now))
            .OrderBy(x => x.EndsAt is null ? 0 : 1).ThenByDescending(x => x.EndsAt).Select(ToData).FirstOrDefault();
    }

    public async Task<IReadOnlyList<Guid>> BlockedAmongAsync(IReadOnlyCollection<Guid> accountIds,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        if (accountIds.Count == 0) return [];
        var now = Utc(_time.GetUtcNow().UtcDateTime);
        var ids = accountIds.ToArray();
        var open = await _db.AccountSanctions.AsNoTracking()
            .Where(x => ids.Contains(x.AccountId) && x.RevokedAt == null && x.Kind != SanctionKind.MUTE)
            .ToListAsync(token);
        return open.Where(x => IsInForce(x, now)).Select(x => x.AccountId).Distinct().ToList();
    }

    public async Task<Guid?> FindAccountAsync(string username, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(username);
        return await _db.Accounts.AsNoTracking().Where(x => x.Username == username).Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(token);
    }

    public async Task<IReadOnlyList<SanctionData>> HistoryAsync(Guid accountId, CancellationToken token = default)
    {
        var all = await _db.AccountSanctions.AsNoTracking().Where(x => x.AccountId == accountId).ToListAsync(token);
        return all.OrderByDescending(x => x.StartsAt).Select(ToData).ToList();
    }

    /// <summary>The ones not lifted; the time is compared here, in UTC, so every provider gives the same answer</summary>
    private async Task<List<AccountSanction>> OpenAsync(Guid accountId, CancellationToken token) =>
        await _db.AccountSanctions.AsNoTracking().Where(x => x.AccountId == accountId && x.RevokedAt == null)
            .ToListAsync(token);

    /// <summary>It starts at its start time and ends at its end time: at the exact end it is over</summary>
    private static bool IsInForce(AccountSanction x, DateTime nowUtc) =>
        Utc(x.StartsAt) <= nowUtc && (x.EndsAt is not { } end || nowUtc < Utc(end));

    private async Task AnnounceAsync(Guid accountId, SanctionKind kind)
    {
        try
        {
            await _cache.PublishAsync(kind == SanctionKind.MUTE ? MuteChangedMessage : DropConnectionMessage,
                accountId);
        }
        catch (Exception e)
        {
            // it is written: a core that did not hear it finds the sanction at the next login
            _logger.LogWarning(e, "The sanction of account {AccountId} was written but not announced", accountId);
        }
    }

    private static DateTime Utc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc), // what MySQL and SQLite give back
    };

    private static string Trim(string value, int max) => value.Length <= max ? value : value[..max];

    private static SanctionData ToData(AccountSanction x) => new(x.Id, x.AccountId, x.Kind, x.Reason, x.Author,
        Utc(x.StartsAt), x.EndsAt is { } e ? Utc(e) : null, x.RevokedAt is { } r ? Utc(r) : null, x.RevokedBy,
        x.RevokeReason);
}
