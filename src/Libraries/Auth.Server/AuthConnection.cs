using System.Net.Sockets;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Auth.Packets;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;

namespace QuantumCore.Auth;

/// <remarks>
/// Sends no Ping, unlike the original, which pings every connection once a minute, the auth one too, and the client
/// answers it at the login screen (S1-85). Here an auth connection lives at most <see cref="HostingOptions.LoginTimeout"/>
/// (it never logs in), and that costs a player nothing: the client opens a new auth connection on every login
/// attempt (connecting drops the old socket), and the server closing the old one at the login screen only puts the
/// client offline, without a message. The one exception, quitting while it waits for the matrix card, is a China
/// login this server does not use.
/// </remarks>
public class AuthConnection : Connection, IAuthConnection
{
    private readonly IServerBase _server;
    private readonly ILogger<AuthConnection> _logger;
    private readonly Version? _minVersion;
    private readonly bool _allowLegacy;

    public Version? ClientVersion { get; set; }

    public int LoginFailures { get; set; }

    public AuthConnection(IServerBase server, TcpClient client, ILogger<AuthConnection> logger,
        [FromKeyedServices(HostingOptions.MODE_AUTH)]
        IPacketReader packetReader, IOptionsMonitor<HostingOptions> hosting)
        : base(logger, packetReader,
            (hosting ?? throw new ArgumentNullException(nameof(hosting))).Get(HostingOptions.MODE_AUTH))
    {
        _server = server;
        _logger = logger;
        var options = hosting.Get(HostingOptions.MODE_AUTH);
        _minVersion = options.MinClientVersion;
        _allowLegacy = options.AllowLegacyClient;
        Init(client);
    }

    protected override void OnHandshakeFinished()
    {
        _server.CallConnectionListener(this);
    }

    protected override Task OnCloseAsync(bool expected = true)
    {
        _server.RemoveConnection(this);

        return Task.CompletedTask;
    }

    protected override async Task OnReceiveAsync(IPacketSerializable packet)
    {
        if (packet is LoginRequest login && !VersionAllowed())
        {
            RefuseVersion(login.Username);
            return;
        }

        await _server.CallListenerAsync(this, packet);
    }

    /// <summary>
    /// S2-26: checked here, before any handler of the login (a plugin's too): a client of ours sends its
    /// <see cref="ClientVersion"/> before the <see cref="LoginRequest"/>; an original client sends none
    /// </summary>
    private bool VersionAllowed() => ClientVersion is { } version
        ? _minVersion is null || version >= _minVersion
        : _allowLegacy;

    private void RefuseVersion(string username)
    {
        _logger.LogInformation("Login of {Username} from {RemoteIp} refused: client version {Version}, at least {Min}",
            username, RemoteIpAddress, ClientVersion?.ToString() ?? "none (original client)",
            _minVersion?.ToString() ?? "a version");
        if (_minVersion is not null && ClientVersion is not null)
        {
            // only to a client that sent its version: an original client does not know this header
            Send(new MinClientVersion
            {
                Major = (ushort)_minVersion.Major, Minor = (ushort)_minVersion.Minor,
                Patch = (ushort)Math.Max(0, _minVersion.Build)
            });
        }

        Send(new LoginFailed { Status = VersionRefused });
    }

    /// <summary>The <see cref="LoginFailed"/> status of a refused version (the original client shows its text for
    /// an unknown status)</summary>
    public const string VersionRefused = "VERSION";

    protected override ServerClock GetClock()
    {
        return _server.Clock;
    }
}