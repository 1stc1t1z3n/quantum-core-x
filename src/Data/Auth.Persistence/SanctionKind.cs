namespace QuantumCore.Auth.Persistence;

public enum SanctionKind : short
{
    NONE = 0,

    /// <summary>The account cannot log in for a while (or until it is lifted)</summary>
    SUSPEND = 1,

    /// <summary>The account cannot log in until it is lifted</summary>
    BAN = 2,

    /// <summary>The account can play but not write in the chat</summary>
    MUTE = 3,
}
