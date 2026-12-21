using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;

namespace QuantumCore.API;

public interface IQuestManager
{
    void InitializePlayer(IPlayerEntity player);

    /// <summary>
    /// Like <see cref="InitializePlayer(IPlayerEntity)"/>, with the quest states the database holds for the player
    /// (QM-03): each quest starts from the state saved under its id. Without it every quest starts empty.
    /// </summary>
    void InitializePlayer(IPlayerEntity player, IReadOnlyCollection<QuestStateData>? saved) => InitializePlayer(player);

    void RegisterQuest(Type questType);
}
