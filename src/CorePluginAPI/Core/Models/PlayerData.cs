using QuantumCore.API.Game.Types;
using QuantumCore.API.Game.Types.Players;
using QuantumCore.API.Game.Types.Skills;

namespace QuantumCore.API.Core.Models;

public sealed class PlayerData
{
    public uint Id { get; set; }
    public Guid AccountId { get; set; }
    public string Name { get; set; } = "";
    public EPlayerClassGendered PlayerClass { get; set; }
    public ESkillGroup SkillGroup { get; set; }
    public ulong PlayTime { get; set; }
    public byte Level { get; set; } = 1;
    public uint Experience { get; set; }
    public uint Gold { get; set; }
    public byte St { get; set; }
    public byte Ht { get; set; }
    public byte Dx { get; set; }
    public byte Iq { get; set; }
    public int PositionX { get; set; }
    public int PositionY { get; set; }
    public long Health { get; set; }
    public long Mana { get; set; }
    public long Stamina { get; set; }
    public uint BodyPart { get; set; }
    public uint HairPart { get; set; }

    /// <summary>The sash's look for the character select (F2-04): vnum − 85000, + 1000 from 19 %; 0 without one</summary>
    public uint SashPart { get; set; }

    /// <summary>
    /// Unix seconds before which no soul stone can be read (the original's quest flag next_time of
    /// training_grandmaster_skill): one wait for all the skills, 8 to 12 hours after a read
    /// </summary>
    public int GrandMasterNextReadTime { get; set; }
    public uint GivenStatusPoints { get; set; }
    public uint AvailableStatusPoints { get; set; }

    /// <summary>How many times <c>/stat-</c> can still take a point back (S2-06, the original's stat_reset_count)</summary>
    public uint StatResetCount { get; set; }
    public uint MinWeaponDamage { get; set; }
    public uint MaxWeaponDamage { get; set; }
    public uint MinAttackDamage { get; set; }
    public uint MaxAttackDamage { get; set; }
    public uint MaxHp { get; set; }
    public uint MaxSp { get; set; }

    /// <summary>HP drawn at each level-up so far (saved, so the max HP is not drawn again on every load).</summary>
    public uint RandomHp { get; set; }

    /// <summary>SP drawn at each level-up so far (saved, so the max SP is not drawn again on every load).</summary>
    public uint RandomSp { get; set; }

    /// <summary>
    /// Alignment (rank), the original's m_iRealAlignment: −200000 to 200000; the client shows a tenth of it and
    /// picks the title and the name colour from that.
    /// </summary>
    public int Alignment { get; set; }
    public EEmpire Empire { get; set; }
    public byte Slot { get; set; }
    public uint AvailableSkillPoints { get; set; }
    public uint? GuildId { get; set; }

    /// <summary>Copy for a snapshot (all members are values or immutable)</summary>
    public PlayerData Clone() => (PlayerData)MemberwiseClone();
}
