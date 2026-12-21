using System.Collections.Concurrent;
using System.Collections.Immutable;
using EnumsNET;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Game.Guild;
using QuantumCore.API.Game.Types.Guild;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;
using QuantumCore.Game.Persistence.Entities.Guilds;
using QuantumCore.Game.Persistence.Extensions;
using GuildMember = QuantumCore.Game.Persistence.Entities.Guilds.GuildMember;

namespace QuantumCore.Game;

public class GuildManager : IGuildManager
{
    private readonly GameDbContext _db;
    private readonly IGuildExperienceManager _experienceManager;
    private readonly TimeProvider _time;
    private readonly GuildOptions _options;
    // static: GuildManager is scoped (one instance per packet), invites must outlive the scope. One per guild and
    // invitee, as the original's map in each guild: two guilds may invite the same player.
    // ponytail: an unanswered invite stays until that guild invites that player again; prune if it ever shows
    private static readonly ConcurrentDictionary<(uint InviteeId, uint GuildId), (uint InviterId, DateTimeOffset Expiry)>
        _pendingInvites = new();

    public GuildManager(GameDbContext db, IGuildExperienceManager experienceManager, TimeProvider time,
        IOptions<GameOptions> options)
    {
        _db = db;
        _experienceManager = experienceManager;
        _time = time;
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value.Guild;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public async Task<GuildData?> GetGuildByNameAsync(string name, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(name);
        var lower = name.ToLowerInvariant(); // one form per name in every provider (SQLite and Postgres compare cases)
        return await _db.Guilds
#pragma warning disable CA1862 // EF translates ToLower to LOWER(); a StringComparison has no SQL translation
            .Where(x => x.Name.ToLower() == lower)
#pragma warning restore CA1862
            .SelectData()
            .FirstOrDefaultAsync(token);
    }

    public async Task<GuildData?> GetGuildByIdAsync(uint id, CancellationToken token)
    {
        return await _db.Guilds
            .Where(x => x.Id == id)
            .SelectData()
            .FirstOrDefaultAsync(token);
    }

    public async Task<GuildData?> GetGuildForPlayerAsync(uint playerId, CancellationToken token = default)
    {
        return await _db.Guilds
            .Where(x => x.Members.Any(m => m.PlayerId == playerId))
            .SelectData()
            .FirstOrDefaultAsync(token);
    }

    public async Task<GuildData> CreateGuildAsync(string name, uint leaderId, CancellationToken token = default)
    {
        var leaderRank = new GuildRank { Position = 1, Name = "Leader", Permissions = GuildRankPermissions.ALL };
        var guild = new Guild
        {
            Name = name,
            OwnerId = leaderId,
            Level = 1,
            Members = new List<GuildMember>
            {
                new GuildMember { PlayerId = leaderId, IsLeader = true, Rank = leaderRank }
            },
            Ranks = Enumerable.Range(2, GuildConstants.RANKS_LENGTH - 1)
                .Select(rank => new GuildRank { Position = (byte)rank, Name = "Member" })
                .Prepend(leaderRank)
                .ToList(),
            MaxMemberCount = GuildConstants.MEMBERS_MAX_DEFAULT
        };
#pragma warning disable VSTHRD103 // use async overload - no because efcore
        _db.Guilds.Add(guild);
#pragma warning restore VSTHRD103
        try
        {
            await _db.SaveChangesAsync(token);
        }
        catch (DbUpdateException e) when (UniqueNames.Violates(e, UniqueNames.GUILD_INDEX))
        {
            // another create took the name (in any case) after the name check: the index refused this one
            // the guild, its ranks and its leader were not written: drop them, keep what the scope had loaded
            foreach (var entry in _db.ChangeTracker.Entries().Where(x => x.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }
            throw new NameInUseException($"The guild name {name} is in use", e);
        }

        await _db.Players
            .Where(x => x.Id == leaderId)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(p => p.GuildId, guild.Id), token);

        return new GuildData
        {
            Id = guild.Id,
            Name = name,
            Level = guild.Level,
            MaxMemberCount = guild.MaxMemberCount,
            OwnerId = leaderId
        };
    }

    public async Task<uint> CreateNewsAsync(uint guildId, string message, uint playerId,
        CancellationToken token = default)
    {
        var guildNews = new GuildNews
        {
            Message = message, PlayerId = playerId, CreatedAt = DateTime.UtcNow, GuildId = guildId
        };
#pragma warning disable VSTHRD103 // use async overload - no because efcore
        _db.GuildNews.Add(guildNews);
#pragma warning restore VSTHRD103
        await _db.SaveChangesAsync(token);
        return guildNews.Id;
    }

    public async Task<bool> HasPermissionAsync(uint playerId, GuildRankPermissions perm,
        CancellationToken token = default)
    {
        var perms = await _db.GuildMembers
            .Where(x => x.PlayerId == playerId)
            .Select(x => x.Rank.Permissions)
            .FirstAsync(token);

        return perms.HasAnyFlags(perm);
    }

    public async Task<ImmutableArray<GuildNewsData>> GetGuildNewsAsync(uint guildId, CancellationToken token = default)
    {
        return
        [
            .. await _db.GuildNews
                .OrderByDescending(x => x.CreatedAt)
                .Where(x => x.GuildId == guildId)
                .Take(GuildConstants.MAX_NEWS_LOAD)
                .Select(x => new GuildNewsData(x.Id, x.Player.Name, x.Message))
                .ToArrayAsync(token)
        ];
    }

    public async Task<bool> DeleteNewsAsync(uint guildId, uint newsId, uint? authorId,
        CancellationToken token = default)
    {
        return await _db.GuildNews
            .Where(x => x.GuildId == guildId && x.Id == newsId && (authorId == null || x.PlayerId == authorId))
            .ExecuteDeleteAsync(token) == 1;
    }

    public Task<bool> IsLeaderAsync(uint playerId, CancellationToken token = default)
    {
        return _db.GuildMembers
            .Where(x => x.PlayerId == playerId && x.IsLeader)
            .AnyAsync(token);
    }

    public async Task<ImmutableArray<GuildRankData>> GetRanksAsync(uint guildId, CancellationToken token)
    {
        return
        [
            .. await _db.GuildRanks
                .Where(x => x.GuildId == guildId)
                .OrderBy(x => x.Position)
                .Take(GuildConstants.RANKS_LENGTH)
                .Select(x => new GuildRankData { Name = x.Name, Permissions = x.Permissions, Position = x.Position })
                .ToArrayAsync(token)
        ];
    }

    public async Task RenameRankAsync(uint guildId, byte position, string packetName, CancellationToken token)
    {
        await _db.GuildRanks
            .Where(x => x.GuildId == guildId && x.Position == position)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.Name, packetName), token);
    }

    public async Task RemoveGuildAsync(uint guildId, CancellationToken token = default)
    {
        // one transaction: the penalties only count if the guild is really gone, and the other way round
        await using var transaction = await _db.Database.BeginTransactionAsync(token);
        var now = Now;
        await _db.Players
            .Where(x => x.Members.Any(m => m.GuildId == guildId))
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.GuildWithdrawnAt, now), token);
        await _db.Players
            .Where(x => x.GuildsToLead.Any(g => g.Id == guildId))
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.GuildDisbandedAt, now), token);
        await _db.Guilds
            .Where(x => x.Id == guildId)
            .ExecuteDeleteAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task ChangePermissionAsync(uint guildId, byte position, GuildRankPermissions permissions,
        CancellationToken token = default)
    {
        await _db.GuildRanks
            .Where(x => x.GuildId == guildId && x.Position == position)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.Permissions, permissions), token);
    }

    public async Task<bool> AddMemberAsync(uint guildId, uint inviteeId, byte rank, CancellationToken token = default)
    {
        // The guild row is locked first (a no-op update), so a second accept waits here until the first commits and
        // then counts its member: the count and the insert are one unit on every provider (MySQL takes its snapshot at
        // the first read, after the lock; SQLite has one writer)
        await using var transaction = await _db.Database.BeginTransactionAsync(token);
        await _db.Guilds.Where(x => x.Id == guildId)
            .ExecuteUpdateAsync(x => x.SetProperty(g => g.MaxMemberCount, g => g.MaxMemberCount), token);
        var max = await _db.Guilds.Where(x => x.Id == guildId).Select(x => (int?)x.MaxMemberCount)
            .FirstOrDefaultAsync(token);
        if (max is null || await _db.GuildMembers.CountAsync(x => x.GuildId == guildId, token) >= max) return false;

#pragma warning disable VSTHRD103 // use async overload - no because efcore
        _db.GuildMembers.Add(new GuildMember { PlayerId = inviteeId, GuildId = guildId, RankPosition = rank });
#pragma warning restore VSTHRD103
        await _db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return true;
    }

    public async Task RemoveMemberAsync(uint playerId, CancellationToken token = default)
    {
        // one transaction: a member must never leave without the withdraw penalty
        await using var transaction = await _db.Database.BeginTransactionAsync(token);
        await _db.GuildMembers
            .Where(x => x.PlayerId == playerId)
            .ExecuteDeleteAsync(token);
        var now = Now;
        await _db.Players
            .Where(x => x.Id == playerId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.GuildWithdrawnAt, now), token);
        await transaction.CommitAsync(token);
    }

    public async Task<GuildJoinPenalty> GetJoinPenaltyAsync(uint playerId, CancellationToken token = default)
    {
        var times = await _db.Players
            .Where(x => x.Id == playerId)
            .Select(x => new { x.GuildWithdrawnAt, x.GuildDisbandedAt })
            .FirstOrDefaultAsync(token);
        var now = Now;
        return new GuildJoinPenalty(
            times?.GuildWithdrawnAt > now.AddDays(-_options.WithdrawDelayDays) ? _options.WithdrawDelayDays : 0,
            times?.GuildDisbandedAt > now.AddDays(-_options.DisbandDelayDays) ? _options.DisbandDelayDays : 0);
    }

    public async Task<bool> SetLeaderAsync(uint guildId, uint playerId, bool toggle,
        CancellationToken token = default)
    {
        return await _db.GuildMembers.Where(x => x.GuildId == guildId && x.PlayerId == playerId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.IsLeader, toggle), token) == 1;
    }

    public virtual async Task<uint> AddExperienceAsync(uint spenderId, uint guildId, uint amount,
        CancellationToken token = default)
    {
        // The guild row is locked first (a no-op update), so two donations at once are added one after the other and
        // each reads what the other left. Level and experience are read from the row, not from what the scope tracked.
        var commitStarted = false;
        try
        {
            await using var transaction = await _db.Database.BeginTransactionAsync(token);
            await _db.Guilds.Where(x => x.Id == guildId)
                .ExecuteUpdateAsync(x => x.SetProperty(g => g.MaxMemberCount, g => g.MaxMemberCount), token);
            var guild = await _db.Guilds.AsNoTracking().Where(x => x.Id == guildId)
                .Select(x => new { x.Level, x.Experience, x.MaxMemberCount }).FirstOrDefaultAsync(token);
            if (guild is null) return 0;

            var (level, experience, used) = Absorb(_experienceManager, guild.Level, guild.Experience, amount);
            if (used == 0) return 0;

            var maxMembers = level == guild.Level ? guild.MaxMemberCount : _experienceManager.GetMaxPlayers(level);
            // the spender may have left this guild: then nothing is added
            var spent = await _db.GuildMembers.Where(x => x.PlayerId == spenderId && x.GuildId == guildId)
                .ExecuteUpdateAsync(x => x.SetProperty(m => m.SpentExperience, m => m.SpentExperience + used), token);
            if (spent == 0) return 0;

            await _db.Guilds.Where(x => x.Id == guildId).ExecuteUpdateAsync(x => x
                .SetProperty(g => g.Level, level)
                .SetProperty(g => g.Experience, experience)
                .SetProperty(g => g.MaxMemberCount, maxMembers), token);
            commitStarted = true;
            await transaction.CommitAsync(CancellationToken.None); // once committing, commit
            return used;
        }
        catch (Exception e) when (commitStarted)
        {
            // the commit (or the end of the transaction after it) failed: it may have landed, so the caller must
            // not give back what it charged
            throw new WriteOutcomeUnknownException("The guild's experience may or may not have been written", e);
        }
    }

    /// <summary>
    /// What a guild at <paramref name="level"/> with <paramref name="experience"/> takes of <paramref name="amount"/>:
    /// each level up needs the experience of its table row, and the guild takes nothing from its maximum level on
    /// </summary>
    internal static (byte Level, uint Experience, uint Used) Absorb(IGuildExperienceManager table, byte level,
        uint experience, uint amount)
    {
        uint used = 0;
        while (amount > 0 && level < GuildConstants.MAX_LEVEL)
        {
            var needed = table.GetNeededExperience(level);
            if (needed <= experience) break; // no row for this level (the last one of the table), or an old value
            var take = Math.Min(amount, needed - experience);
            experience += take;
            amount -= take;
            used += take;
            if (experience == needed)
            {
                level++;
                experience = 0;
            }
        }

        return (level, experience, used);
    }

    public bool TrackInvite(uint inviteeId, uint guildId, uint inviterId)
    {
        var now = _time.GetUtcNow();
        var invite = (inviterId, now + GuildConstants.INVITE_TIMEOUT);
        var key = (inviteeId, guildId);
        // the original sends nothing while the first invite is pending; an expired one is replaced
        while (true)
        {
            if (_pendingInvites.TryAdd(key, invite)) return true;
            if (!_pendingInvites.TryGetValue(key, out var old)) continue;
            if (old.Expiry > now) return false;
            if (_pendingInvites.TryUpdate(key, invite, old)) return true;
        }
    }

    public (bool Exists, uint InviterId) GetPendingInvite(uint inviteeId, uint guildId) =>
        _pendingInvites.TryGetValue((inviteeId, guildId), out var invite) && invite.Expiry > _time.GetUtcNow()
            ? (true, invite.InviterId)
            : (false, 0);

    public void ClearInvite(uint inviteeId, uint guildId) => _pendingInvites.TryRemove((inviteeId, guildId), out _);
}
