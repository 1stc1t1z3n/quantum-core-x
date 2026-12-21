using System.Diagnostics;
using QuantumCore.API.Game.Types.Skills;

namespace QuantumCore.API.Game.Skills;

[DebuggerDisplay("Skill ({SkillId}) - MasterType: {MasterType}, Level: {Level}")]
public class Skill : ISkill
{
    public ESkill SkillId { get; set; }
    public uint PlayerId { get; set; }
    public ESkillMasterType MasterType { get; set; }
    public ESkillLevel Level { get; set; }
    public int NextReadTime { get; set; }
    public uint ReadsRequired { get; set; }

    /// <summary>
    /// Every soul stone read of this skill at grand master, never reset (the original's quest flag
    /// training_grandmaster_skill.skill{vnum}): past the level's maximum the read always succeeds
    /// </summary>
    public uint GrandMasterReads { get; set; }

    /// <summary>A copy of every field, for what is handed to another thread (the write-behind queue)</summary>
    public Skill Clone() => (Skill)MemberwiseClone();
}
