using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;

namespace QuantumCore.Game;

public interface IPlayerManager
{
    /// <summary>
    /// Tries to get a player by account ID + slot
    /// First tries to load player from cache then from database.
    /// If player is not found in cache but in database: The cache will be updated.
    /// </summary>
    Task<PlayerData?> GetPlayerAsync(Guid accountId, byte slot);

    /// <summary>
    /// Tries to get a player by player ID
    /// First tries to load player from cache then from database.
    /// If player is not found in cache but in database: The cache will be updated.
    /// </summary>
    Task<PlayerData?> GetPlayerAsync(uint playerId);

    /// <summary>
    /// Gets all players for account ID
    /// </summary>
    Task<PlayerData[]> GetPlayersAsync(Guid accountId);

    Task<bool> IsNameInUseAsync(string name);

    /// <summary>
    /// Creates a new player and persists it in the database and the cache
    /// </summary>
    /// <returns>The slot of the newly created player</returns>
    /// <exception cref="NameInUseException">Another character has this name, ignoring case (a create that raced this one)</exception>
    Task<PlayerData> CreateAsync(Guid accountId, string playerName, EPlayerClassGendered @class, byte appearance);

    /// <returns>false if the character is in play (a session of it is alive in this core): nothing was deleted</returns>
    Task<bool> DeletePlayerAsync(PlayerData player);
    Task SetPlayerEmpireAsync(Guid accountId, uint playerId, EEmpire empire);
    Task SetPlayerAsync(PlayerData data);

    /// <summary>
    /// Character select: raises the character's session number in the database and returns it. Only the session
    /// that holds the last number can write the character (ADR-003); read the character after this.
    /// </summary>
    Task<long> BeginSessionAsync(uint playerId);
}