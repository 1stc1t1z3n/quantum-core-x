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

    /// <summary>S1-138: game server, from the login, in every phase: a connection that sends packets but answers no
    /// Ping (a Pong every 5 s) for this long closes, and saves the character like any close. Without it a client that
    /// never answers kept the character busy for as long as it sent anything: the account key (kept alive by Pongs)
    /// expires within seconds, the auth lets a new login in, and the game refuses the character that is "still in".
    /// 60 s like <see cref="IdleTimeout"/>: raise both together for slow loading screens. A check that runs late (the
    /// process stopped) restarts the count; a stopped tick delays the Ping and the read, so it counts. 0: off</summary>
    public TimeSpan PongTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>A connection not logged in by then closes, even if it keeps sending (handshakes, Pongs). An auth
    /// connection never logs in: the client leaves it once it has the login key, and reconnects to log in again</summary>
    public TimeSpan LoginTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Connections open at once from one IP address (IPv6: one /64), counted per server (auth and game
    /// apart); one more is closed on accept (S1-84). 5 lets a family or a CGNAT play and stops big multi-account
    /// farms; 0: no limit</summary>
    public int MaxConnectionsPerIp { get; set; } = 5;

    /// <summary>Auth server (S2-26): a client that sends a version below this one cannot log in ("1.2.0"); null: no
    /// minimum</summary>
    public Version? MinClientVersion { get; set; }

    /// <summary>Auth server (S2-26): an original client, which sends no version, can log in</summary>
    public bool AllowLegacyClient { get; set; } = true;

    /// <summary>A client sends major.minor.patch: a minimum with a revision ("1.2.0.5") would refuse them all</summary>
    public bool MinClientVersionIsValid => MinClientVersion is null || MinClientVersion.Revision < 0;

    public const string MinClientVersionError =
        "Hosting:MinClientVersion is major.minor.patch (\"1.2.0\"), without a revision: a client sends no revision";

    /// <summary>S2-09: wrong logins on one auth connection (a wrong password, an unknown account, a login while
    /// locked) before it closes. The client opens a new auth connection for every attempt, so this only stops a bot
    /// that keeps one open; 0: no limit</summary>
    public int MaxLoginFailuresPerConnection { get; set; } = 3;

    /// <summary>S2-09: wrong logins from one IP address (IPv6: one /64), counted by the auth and every game core
    /// together (wrong passwords, unknown accounts, refused TokenLogins), before the auth refuses its logins until
    /// <see cref="LoginLockout"/> passes without another. 0: no limit</summary>
    public int MaxLoginFailuresPerIp { get; set; } = 10;

    /// <summary>S2-09: wrong passwords for one account, from any IP, before the auth refuses its logins until
    /// <see cref="LoginLockout"/> passes without another. Well above <see cref="MaxLoginFailuresPerIp"/>: one IP
    /// alone cannot lock someone else's account, it takes several. A correct login clears it; 0: no limit</summary>
    public int MaxLoginFailuresPerAccount { get; set; } = 30;

    /// <summary>S2-09: a login lock ends this long after the last failure that counted (the logins refused while
    /// locked do not count)</summary>
    public TimeSpan LoginLockout { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The login limits are not negative and the lockout is above 0 (a PEXPIRE of 0 deletes the counter)</summary>
    public bool LoginLimitsAreValid => MaxLoginFailuresPerConnection >= 0 && MaxLoginFailuresPerIp >= 0 &&
                                       MaxLoginFailuresPerAccount >= 0 && LoginLockout > TimeSpan.Zero;

    public const string LoginLimitsError =
        "Hosting:MaxLoginFailuresPerConnection, PerIp and PerAccount cannot be negative and Hosting:LoginLockout must be above 0";

    /// <summary>S2-01: bytes that may wait for a client that does not read them (its own TCP buffers full) before it
    /// is disconnected. Entering a zone with 100 players and 200 monsters in view is 18.5 KB (CrowdedZoneBytesTests), so
    /// 1 MiB is over 50 such entries; a client in ordinary traffic that stops reading meets the
    /// <see cref="PongTimeout"/> first</summary>
    public int MaxQueuedSendBytes { get; set; } = 1024 * 1024;

    /// <summary>One packet can take 64 KiB: a limit below that would disconnect a client that reads</summary>
    public bool MaxQueuedSendBytesIsValid => MaxQueuedSendBytes >= 64 * 1024;

    public const string MaxQueuedSendBytesError = "Hosting:MaxQueuedSendBytes must be at least 65536";

    /// <summary>The negotiated cipher of this server (ADR-005): off by default</summary>
    public CipherOptions Cipher { get; set; } = new();

    /// <summary>Packets a connection may send per second (S2-35)</summary>
    public PacketLimitOptions PacketLimits { get; set; } = new();
}
