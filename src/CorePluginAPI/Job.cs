using QuantumCore.API.Game.Types.Entities;

namespace QuantumCore.API;

public class Job
{
    public byte Ht { get; set; }
    public byte St { get; set; }
    public byte Dx { get; set; }
    public byte Iq { get; set; }
    public uint StartHp { get; set; }
    public uint StartSp { get; set; }
    public uint HpPerHt { get; set; }
    public uint SpPerIq { get; set; }
    /// <summary>HP gained per level: a draw between min and max (inclusive), kept on the character.</summary>
    public uint HpPerLevelMin { get; set; }
    public uint HpPerLevelMax { get; set; }
    /// <summary>SP gained per level: a draw between min and max (inclusive), kept on the character.</summary>
    public uint SpPerLevelMin { get; set; }
    public uint SpPerLevelMax { get; set; }
    public EPoint AttackStatus { get; set; }
}