namespace QuantumCore.Game.Persistence;

public enum GmCommandResult : short
{
    NONE = 0,

    /// <summary>The handler ran to its end (what it told the player is not recorded)</summary>
    EXECUTED = 1,

    /// <summary>Not allowed, or the arguments did not parse: nothing ran</summary>
    REFUSED = 2,

    /// <summary>The handler threw</summary>
    FAILED = 3,
}
