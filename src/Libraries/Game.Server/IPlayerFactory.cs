using QuantumCore.API;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;

namespace QuantumCore.Game;

public interface IPlayerFactory
{
    /// <summary>
    /// Creates a player entity and triggers the loads additional data before returning the entity itself.
    /// </summary>
    /// <param name="sessionNumber">The number <see cref="IPlayerManager.BeginSessionAsync"/> returned for this selection</param>
    Task<IPlayerEntity> CreatePlayerAsync(IGameConnection connection, PlayerData player, long sessionNumber = 0);
}