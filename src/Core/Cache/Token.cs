namespace QuantumCore.Cache;

public class Token
{
    public Guid AccountId { get; set; }
    public string Username { get; set; } = "";

    /// <summary>Client IP that logged in at auth (normalized, see Connection.RemoteIpAddress); only it may use the token.</summary>
    public string Ip { get; set; } = "";

    /// <summary>The account's language ("pt" or "en"); null when it never chose one (the game's default then)</summary>
    public string? Language { get; set; }
}
