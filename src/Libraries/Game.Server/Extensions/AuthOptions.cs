namespace QuantumCore.Game.Extensions;

public class AuthOptions
{
    /// <summary>Where the auth server listens for the calls of the game (an internal address, never a public one)</summary>
    public string BaseUrl { get; set; } = "http://localhost:5000";
}
