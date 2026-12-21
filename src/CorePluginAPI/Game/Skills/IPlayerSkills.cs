using QuantumCore.API.Game.Types.Skills;
using QuantumCore.API.Game.World;

namespace QuantumCore.API.Game.Skills;

public interface IPlayerSkills
{
    Task LoadAsync();

    /// <summary>
    /// Queues a copy of every skill row for the write-behind (no I/O): inside a write unit they commit with it
    /// </summary>
    void Save();

    ISkill? this[ESkill skillId] { get; }

    void SetSkillGroup(ESkillGroup skillGroup);
    void ClearSkills();
    void ClearSubSkills();
    void Reset(ESkill skillId);
    void SetLevel(ESkill skillId, ESkillLevel level);
    void SkillUp(ESkill skillId, ESkillLevelMethod method = ESkillLevelMethod.POINT);
    bool CanUse(ESkill skillId);

    /// <summary>
    /// Send skill info to client
    /// </summary>
    void Send();

    bool LearnSkillByBook(ESkill skillId);
    void SetSkillNextReadTime(ESkill skillId, int time);

    /// <summary>
    /// Cast an active (non-passive) skill, paying its SP (or HP) cost. Using an active toggle skill switches it
    /// off for free. Returns false if unavailable, on cooldown, unaffordable, if its buff would give nothing or if
    /// <paramref name="target"/> (the one the client aimed at, null for none) is too far for the skill.
    /// </summary>
    bool UseActiveSkill(ESkill skillId, IEntity? target = null);
}
