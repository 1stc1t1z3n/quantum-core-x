using System.Net.Sockets;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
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

    public int LoginFailures { get; set; }

    public AuthConnection(IServerBase server, TcpClient client, ILogger<AuthConnection> logger,
        [FromKeyedServices(HostingOptions.MODE_AUTH)]
        IPacketReader packetReader, IOptionsMonitor<HostingOptions> hosting)
        : base(logger, packetReader,
            (hosting ?? throw new ArgumentNullException(nameof(hosting))).Get(HostingOptions.MODE_AUTH))
    {
        _server = server;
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
        await _server.CallListenerAsync(this, packet);
    }

    protected override ServerClock GetClock()
    {
        return _server.Clock;
    }
}