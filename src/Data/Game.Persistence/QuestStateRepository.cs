using Microsoft.EntityFrameworkCore;
using QuantumCore.API.Core.Models;

namespace QuantumCore.Game.Persistence;

/// <summary>Reads the quest states of a player (QM-03). Writing goes through <see cref="WriteBehindQueue.SaveQuestState"/>.</summary>
public interface IQuestStateRepository
{
    /// <summary>Every state saved for the player, under the ids they were saved with (also those of quests that no longer exist)</summary>
    Task<QuestStateData[]> GetAsync(uint playerId);
}

public sealed class QuestStateRepository(GameDbContext db) : IQuestStateRepository
{
    public async Task<QuestStateData[]> GetAsync(uint playerId)
    {
        var quests = await db.PlayerQuests.AsNoTracking().Where(x => x.PlayerId == playerId)
            .Select(x => new { x.QuestId, x.State }).ToListAsync();
        var flags = await db.PlayerQuestFlags.AsNoTracking().Where(x => x.PlayerId == playerId)
            .Select(x => new { x.QuestId, x.Name, x.Value }).ToListAsync();
        var byQuest = flags.ToLookup(x => x.QuestId);
        return [.. quests.Select(q => new QuestStateData(q.QuestId, q.State,
            [.. byQuest[q.QuestId].Select(f => new KeyValuePair<string, int>(f.Name, f.Value))]))];
    }
}
