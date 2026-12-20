using System.ComponentModel.DataAnnotations;

namespace QuantumCore;

public class HostingOptions
{
    public const string MODE_AUTH = "auth";
    public const string MODE_GAME = "game";
    [Required] public ushort Port { get; set; }
    public string? IpAddress { get; set; }
    public string? AdvertisedIpAddress { get; set; }

    /// <summary>A connection that sends no packet for this long closes (SEC-06): a packet that never arrives whole,
    /// or no Pong to the Ping the game server sends every 5 s. 60 s like the original (a ping every 60 s): a slow
    /// machine on the loading screen blocks the client's loop</summary>
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>A connection not logged in by then closes, even if it keeps sending (handshakes, Pongs). An auth
    /// connection never logs in: the client leaves it once it has the login key, and reconnects to log in again</summary>
    public TimeSpan LoginTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
