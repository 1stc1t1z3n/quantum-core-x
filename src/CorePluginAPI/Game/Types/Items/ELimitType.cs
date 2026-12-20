namespace QuantumCore.API.Game.Types.Items;

public enum ELimitType
{
    UNKNOWN = 0,
    LEVEL = 1,
    STR = 2,
    DEX = 3,
    INT = 4,
    CON = 5,
    PCBANG = 6,

    /// <summary>Socket 0 is the end (unix seconds), counted from creation</summary>
    REAL_TIME = 7,

    /// <summary>Socket 0 holds the duration until first use; then the end, as REAL_TIME, and socket 1 the uses</summary>
    REAL_TIME_START_FIRST_USE = 8,

    /// <summary>Socket 0 is the seconds left, counted only while worn (not handled yet: no costume uses it)</summary>
    TIMER_BASED_ON_WEAR = 9
}