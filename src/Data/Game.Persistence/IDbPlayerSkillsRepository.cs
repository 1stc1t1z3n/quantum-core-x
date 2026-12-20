using QuantumCore.API;
using QuantumCore.API.Game.Skills;
using QuantumCore.Game.Persistence.Entities;

namespace QuantumCore.Game.Persistence;

public interface IDbPlayerSkillsRepository : IPlayerSkillsRepository
{
    Task SavePlayerSkillAsync(Skill skill);

    Task<PlayerAffect[]> GetPlayerAffectsAsync(uint playerId);

    /// <summary>Replaces the saved affects of the player with these.</summary>
    Task SavePlayerAffectsAsync(uint playerId, IReadOnlyCollection<PlayerAffect> affects);
}
