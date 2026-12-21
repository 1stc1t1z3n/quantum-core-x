namespace QuantumCore.Game.Quest;

/// <summary>An item of a reward: a new item of this kind and size is created for each player the reward is given to</summary>
public readonly record struct QuestRewardItem(uint Vnum, byte Count = 1);

/// <summary>What a quest step gives, all at once or nothing (<see cref="Quest.CompleteAsync"/>); can be used many times</summary>
/// <param name="Gold">Yang</param>
/// <param name="Experience">Experience points</param>
/// <param name="Items">What to create and give, each in the first free slot</param>
public sealed record QuestReward(uint Gold = 0, uint Experience = 0, IReadOnlyList<QuestRewardItem>? Items = null);

public enum QuestRewardResult
{
    /// <summary>The step moved on and the reward was given</summary>
    Granted,

    /// <summary>The quest is not in the state the step expects (already done, or never started): nothing changed</summary>
    WrongState,

    /// <summary>The items do not fit the inventory: nothing changed</summary>
    NoSpace,

    /// <summary>The yang would pass what a player can hold: nothing changed</summary>
    TooMuchGold,

    /// <summary>The player cannot receive now (dead, leaving, warping, session ended): nothing changed</summary>
    Unavailable,

    /// <summary>Another reward of this player waits for the database: try again after it</summary>
    Busy,
}
