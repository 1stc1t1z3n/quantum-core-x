using QuantumCore.API.Core.Models;

namespace QuantumCore.Game.Quest;

/// <summary>What a quest step gives, all at once or nothing (<see cref="Quest.CompleteAsync"/>)</summary>
/// <param name="Gold">Yang</param>
/// <param name="Experience">Experience points</param>
/// <param name="Items">New items (<c>IItemManager.CreateItem</c>), each placed in the first free slot</param>
public sealed record QuestReward(uint Gold = 0, uint Experience = 0, IReadOnlyList<ItemInstance>? Items = null);

public enum QuestRewardResult
{
    /// <summary>The step moved on and the reward was given</summary>
    Granted,

    /// <summary>The quest is not in the state the step expects (already done, or never started): nothing changed</summary>
    WrongState,

    /// <summary>The items do not fit the inventory: nothing changed, the state is back where it was</summary>
    NoSpace,

    /// <summary>The yang would pass what a player can hold: nothing changed</summary>
    TooMuchGold,
}
