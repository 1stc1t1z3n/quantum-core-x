using Microsoft.EntityFrameworkCore;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.Game.Persistence.Entities;
using QuantumCore.Game.Persistence.Extensions;

namespace QuantumCore.Game.Persistence;

public class DbPlayerRepository : IDbPlayerRepository
{
    private readonly GameDbContext _db;
    private readonly WriteBehindQueue _writeBehind;
    private readonly PlayerSession? _session;

    public DbPlayerRepository(GameDbContext db, WriteBehindQueue writeBehind, PlayerSession? session = null)
    {
        _db = db;
        _writeBehind = writeBehind;
        _session = session;
    }

    public async Task<PlayerData[]> GetPlayersAsync(Guid accountId)
    {
        await _writeBehind.FlushAsync();
        var playersWithUnpopulatedSlot = await _db.Players
            .AsNoTracking()
            .Where(x => x.AccountId == accountId)
            .OrderBy(x => x.Id)
            .SelectPlayerData()
            .ToArrayAsync();

        return playersWithUnpopulatedSlot
            .AssignIncrementalSlots();
    }

    public async Task<bool> IsNameInUseAsync(string name)
    {
        // case-insensitive in every provider, as the world's lookup (MySQL is by its collation, SQLite and Postgres not)
        ArgumentNullException.ThrowIfNull(name);
        var lower = name.ToLowerInvariant();
#pragma warning disable CA1862 // EF translates ToLower to LOWER(); a StringComparison has no SQL translation
        return await _db.Players.AnyAsync(x => x.Name.ToLower() == lower);
#pragma warning restore CA1862
    }

    public async Task CreateAsync(PlayerData player)
    {
        ArgumentNullException.ThrowIfNull(player);
        var entity = new Player
        {
            Id = player.Id,
            AccountId = player.AccountId,
            Name = player.Name,
            PlayerClass = (byte)player.PlayerClass,
            SkillGroup = (byte)player.SkillGroup,
            PlayTime = player.PlayTime,
            Level = player.Level,
            Experience = player.Experience,
            Gold = player.Gold,
            St = player.St,
            Ht = player.Ht,
            Dx = player.Dx,
            Iq = player.Iq,
            PositionX = player.PositionX,
            PositionY = player.PositionY,
            Health = player.Health,
            Mana = player.Mana,
            Stamina = player.Stamina,
            BodyPart = player.BodyPart,
            HairPart = player.HairPart,
            SashPart = player.SashPart,
            GrandMasterNextReadTime = player.GrandMasterNextReadTime,
            GivenStatusPoints = player.GivenStatusPoints,
            AvailableStatusPoints = player.AvailableStatusPoints,
            AvailableSkillPoints = player.AvailableSkillPoints,
            RandomHp = player.RandomHp,
            RandomSp = player.RandomSp,
            Alignment = player.Alignment,
            StatResetCount = player.StatResetCount,
            Empire = player.Empire,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Add(entity);
        try
        {
            await _db.SaveChangesAsync();
        }
        catch (DbUpdateException e) when (UniqueNames.Violates(e, UniqueNames.PLAYER_INDEX))
        {
            // another create took the name (in any case) after the name check: the index refused this one
            _db.Entry(entity).State = EntityState.Detached;
            throw new NameInUseException($"The name {player.Name} is in use", e);
        }

        player.Id = entity.Id;
    }

    /// <summary>
    /// Deletes the character unless a session of it is alive in this core (selected, playing or still logging out).
    /// A session in another core loses its rows with this one: the queue refuses what it writes of a character with
    /// no row, and that session ends (ADR-003); one connection per account keeps it from happening.
    /// </summary>
    public async Task<bool> DeletePlayerAsync(PlayerData player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (_writeBehind.IsInPlay(player.Id)) return false;
        await _writeBehind.FlushAsync(); // a queued item insert after the delete would break the foreign key
        // The movement log keeps what the character had: one line per item and the yang, in the same transaction as the
        // delete (there is no foreign key, so the lines stay)
        await using var tx = await _db.Database.BeginTransactionAsync();
        var now = DateTime.UtcNow;
        var operation = Guid.NewGuid();
        var gold = await _db.Players.Where(x => x.Id == player.Id).Select(x => (long)x.Gold).FirstOrDefaultAsync();
        foreach (var item in await _db.Items.Where(x => x.PlayerId == player.Id)
                     .Select(x => new { x.Id, x.ItemId, x.Count }).ToListAsync())
        {
            _db.ItemMovements.Add(new ItemMovement
            {
                At = now, Reason = (short)MoveReason.CharacterDeleted, OperationId = operation, ItemId = item.Id,
                Vnum = item.ItemId, Count = item.Count, FromPlayerId = player.Id,
            });
        }

        if (gold != 0)
        {
            _db.YangMovements.Add(new YangMovement
            {
                At = now, Reason = (short)MoveReason.CharacterDeleted, OperationId = operation, PlayerId = player.Id,
                Delta = -gold, BalanceAfter = 0,
            });
        }

        await _db.SaveChangesAsync();
        await _db.Players.Where(x => x.Id == player.Id).ExecuteDeleteAsync();
        await tx.CommitAsync();
        return true;
    }

    public async Task UpdateEmpireAsync(Guid accountId, uint playerId, EEmpire empire)
    {
        await _db.Players
            .Where(x => x.AccountId == accountId && x.Id == playerId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.Empire, empire));
    }

    /// <summary>Through the write-behind queue; returns when it is committed (used when the player leaves)</summary>
    public Task SetPlayerAsync(PlayerData data) => _writeBehind.SavePlayerCommittedAsync(data, _session);

    /// <summary>
    /// Character select: what the queue holds is written first (the session that is leaving keeps its changes), then
    /// in one transaction the character's number goes up by one and is read back. Only the last number writes the
    /// character; the character and its items, affects, skills and bar are read after this.
    /// </summary>
    public async Task<long> BeginSessionAsync(uint playerId)
    {
        await _writeBehind.FlushAsync();
        await using var tx = await _db.Database.BeginTransactionAsync();
        var updated = await _db.Players.Where(x => x.Id == playerId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.SessionNumber, p => p.SessionNumber + 1));
        if (updated == 0)
        {
            throw new InvalidOperationException($"Player {playerId} was not found");
        }

        var number = await _db.Players.AsNoTracking().Where(x => x.Id == playerId).Select(x => x.SessionNumber)
            .SingleAsync();
        await tx.CommitAsync();
        return number;
    }

    public async Task<AffectData[]> GetAffectsAsync(uint playerId)
    {
        return await _db.PlayerAffects.AsNoTracking()
            .Where(x => x.PlayerId == playerId)
            .Select(x => new AffectData(x.Type, x.ApplyOn, x.Value, x.Flag, x.Duration, x.SpCost))
            .ToArrayAsync();
    }

    internal static void CopyTo(PlayerData data, Player entity)
    {
        entity.Empire = data.Empire;
        entity.PlayerClass = (byte)data.PlayerClass;
        entity.SkillGroup = (byte)data.SkillGroup;
        entity.PlayTime = data.PlayTime;
        entity.Level = data.Level;
        entity.Experience = data.Experience;
        entity.Gold = data.Gold;
        entity.St = data.St;
        entity.Ht = data.Ht;
        entity.Dx = data.Dx;
        entity.Iq = data.Iq;
        entity.PositionX = data.PositionX;
        entity.PositionY = data.PositionY;
        entity.Health = data.Health;
        entity.Mana = data.Mana;
        entity.Stamina = data.Stamina;
        entity.BodyPart = data.BodyPart;
        entity.HairPart = data.HairPart;
        entity.SashPart = data.SashPart;
        entity.GrandMasterNextReadTime = data.GrandMasterNextReadTime;
        // not the Name: it never changes after the create, and a copy cached before UniqueNamesIgnoreCase renamed
        // a duplicate would write the old name back and break the unique index
        entity.GivenStatusPoints = data.GivenStatusPoints;
        entity.AvailableStatusPoints = data.AvailableStatusPoints;
        entity.AvailableSkillPoints = data.AvailableSkillPoints;
        entity.RandomHp = data.RandomHp;
        entity.RandomSp = data.RandomSp;
        entity.Alignment = data.Alignment;
        entity.StatResetCount = data.StatResetCount;
    }

    public async Task<PlayerData?> GetPlayerAsync(uint playerId)
    {
        // TODO: optimize/refactor this part while maintaining Slot field correctness
        // (needed to avoid overwriting `players:..` cache keys when Slot is assigned default zero value for all players)
        // Note that currently this method is not used in production code
        await _writeBehind.FlushAsync();
        var accountId = await _db.Players
            .AsNoTracking()
            .Where(x => x.Id == playerId)
            .Select(x => x.AccountId)
            .SingleOrDefaultAsync();

        if (accountId == Guid.Empty)
        {
            return null;
        }

        var playersWithUnpopulatedSlot = await _db.Players
            .AsNoTracking()
            .Where(x => x.AccountId == accountId)
            .OrderBy(x => x.Id)
            .SelectPlayerData()
            .ToArrayAsync();

        return playersWithUnpopulatedSlot
            .AssignIncrementalSlots()
            .SingleOrDefault(x => x.Id == playerId);
    }
}