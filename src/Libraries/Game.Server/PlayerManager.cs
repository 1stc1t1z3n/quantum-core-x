using Game.Caching;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.Game.Extensions;
using QuantumCore.Game.Persistence;

namespace QuantumCore.Game;

public class PlayerManager : IPlayerManager
{
    private readonly IDbPlayerRepository _dbPlayerRepository;
    private readonly ICachePlayerRepository _cachePlayerRepository;
    private readonly ILogger<PlayerManager> _logger;
    private readonly IJobManager _jobManager;
    private readonly GameOptions _gameOptions;

    public PlayerManager(IDbPlayerRepository dbPlayerRepository, ICachePlayerRepository cachePlayerRepository,
        ILogger<PlayerManager> logger, IJobManager jobManager, IOptions<GameOptions> gameOptions)
    {
        ArgumentNullException.ThrowIfNull(gameOptions);
        _dbPlayerRepository = dbPlayerRepository;
        _cachePlayerRepository = cachePlayerRepository;
        _logger = logger;
        _jobManager = jobManager;
        _gameOptions = gameOptions.Value;
    }

    /// <summary>
    /// Character select: always from the database (after the write-behind queue), never the cache, so a cache
    /// behind or ahead of the database brings no rollback and no dupe (ADR-003)
    /// </summary>
    public async Task<PlayerData?> GetPlayerAsync(Guid accountId, byte slot)
    {
        var players = await _dbPlayerRepository.GetPlayersAsync(accountId);
        var player = players.FirstOrDefault(p => p.Slot == slot);
        if (player is null)
        {
            _logger.LogWarning("Could not find player for account {AccountId} at slot {Slot}", accountId, slot);
            return null;
        }

        await _cachePlayerRepository.SetPlayerAsync(player);
        return player;
    }

    public async Task<PlayerData?> GetPlayerAsync(uint playerId)
    {
        var cachedPlayer = await _cachePlayerRepository.GetPlayerAsync(playerId);
        if (cachedPlayer is null)
        {
            var player = await _dbPlayerRepository.GetPlayerAsync(playerId);
            if (player is null)
            {
                _logger.LogWarning("Could not find player with ID {PlayerId}", playerId);
            }
            else
            {
                await _cachePlayerRepository.SetPlayerAsync(player);
                return player;
            }
        }

        return cachedPlayer;
    }

    public Task<long> BeginSessionAsync(uint playerId) => _dbPlayerRepository.BeginSessionAsync(playerId);

    public async Task SetPlayerAsync(PlayerData data)
    {
        // The write-behind queue updates the cache after the commit (ADR-003), so the cache is never ahead of
        // the database, also for a change the database refused
        await _dbPlayerRepository.SetPlayerAsync(data);
    }

    public async Task<PlayerData[]> GetPlayersAsync(Guid accountId)
    {
        // get players always from db not from cache

        var players = await _dbPlayerRepository.GetPlayersAsync(accountId);

        // update cache
        await Task.WhenAll(players.Select((x, _) => _cachePlayerRepository.SetPlayerAsync(x)));

        return players;
    }

    public Task<bool> IsNameInUseAsync(string name)
    {
        return _dbPlayerRepository.IsNameInUseAsync(name);
    }

    public async Task<PlayerData> CreateAsync(Guid accountId, string playerName, EPlayerClassGendered @class,
        byte appearance)
    {
        var job = _jobManager.Get(@class);

        if (job is null)
        {
            throw new InvalidOperationException($"Job was not found for class {@class}");
        }

        var existingPlayers = await _dbPlayerRepository.GetPlayersAsync(accountId);

        if (existingPlayers.Length >= PlayerConstants.MAX_PLAYERS_PER_ACCOUNT)
        {
            throw new InvalidOperationException("Already have max allowed players for this account");
        }

        EEmpire empire;
        if (existingPlayers.Length > 0)
        {
            // reuse empire from first character
            empire = existingPlayers[0].Empire;
        }
        else
        {
            var empireFromCache = await _cachePlayerRepository.GetTempEmpireAsync(accountId);
            if (empireFromCache is null)
            {
                _logger.LogError("No empire has been selected before. This should not happen");
                throw new InvalidOperationException("No empire has been selected before. This should not happen.");
            }

            empire = empireFromCache.Value;
        }

        // Create player data
        var player = new PlayerData
        {
            Id = 0,
            AccountId = accountId,
            Name = playerName,
            PlayerClass = @class,
            PositionX = (int)_gameOptions.Empire[empire].X,
            PositionY = (int)_gameOptions.Empire[empire].Y,
            St = job.St,
            Iq = job.Iq,
            Dx = job.Dx,
            Ht = job.Ht,
            Health = job.StartHp,
            Mana = job.StartSp,
            Empire = empire,
            Slot = (byte)existingPlayers.Length,
            BodyPart = appearance
        };


        await _dbPlayerRepository.CreateAsync(player);
        await _cachePlayerRepository.CreateAsync(player);

        return player;
    }

    public async Task<bool> DeletePlayerAsync(PlayerData player)
    {
        if (!await _dbPlayerRepository.DeletePlayerAsync(player)) return false;
        await _cachePlayerRepository.DeletePlayerAsync(player);
        return true;
    }

    public async Task SetPlayerEmpireAsync(Guid accountId, uint playerId, EEmpire empire)
    {
        await _dbPlayerRepository.UpdateEmpireAsync(accountId, playerId, empire);
    }
}