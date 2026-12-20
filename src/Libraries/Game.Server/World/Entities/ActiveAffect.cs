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
    public long ExpiryEventId { get; set; } = -1;

    /// <summary><see cref="Environment.TickCount64"/> when it ends; 0 = no end. Saved as the seconds left.</summary>
    public long EndsAtTick { get; init; }

    // Affect types of the original (affect.h) with special rules.
    public const uint REVIVE_INVISIBLE = 215;
    public const uint POLYMORPH = 220;
    public const uint WAR_FLAG = 222;
    public const uint BLOCK_CHAT = 223;
    private const uint PREMIUM_START = 500;
    private const uint PREMIUM_END = 509;

    /// <summary>Not saved on warp/relogin (IS_NO_SAVE_AFFECT in the original).</summary>
    public static bool IsNoSave(uint type) =>
        type is WAR_FLAG or REVIVE_INVISIBLE or >= PREMIUM_START and <= PREMIUM_END;

    /// <summary>Kept on death (IS_NO_CLEAR_ON_DEATH_AFFECT and the no-save ones in the original).</summary>
    public static bool SurvivesDeath(uint type) => type is BLOCK_CHAT or >= 500 and < 600 || IsNoSave(type);
}
