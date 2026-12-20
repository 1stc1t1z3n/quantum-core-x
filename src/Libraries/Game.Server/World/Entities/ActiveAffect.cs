using QuantumCore.API.Game.Types.Items;

namespace QuantumCore.Game.World.Entities;

public class ActiveAffect
{
    public uint Type { get; init; }
    public EApplyType ApplyOn { get; init; }
    public int Value { get; init; }
    public uint Flag { get; init; }
    public int SpCost { get; init; }
    public bool IsPassive { get; init; }

    /// <summary>As given, in seconds; 0 or less: lasts until removed</summary>
    public int Duration { get; init; }

    /// <summary>An affect with an SP cost: seconds left, counted down by its drain</summary>
    public int SecondsLeft { get; set; }
    public long ExpiryEventId { get; set; } = -1;
}
