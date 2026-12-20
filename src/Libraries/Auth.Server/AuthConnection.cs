using System.Net.Sockets;
using Microsoft.Extensions.Options;
using QuantumCore.API;
using QuantumCore.API.Core.Timekeeping;
using QuantumCore.Core.Networking;
using QuantumCore.Networking;

namespace QuantumCore.Auth;

public class AuthConnection : Connection, IAuthConnection
{
    private readonly IServerBase _server;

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