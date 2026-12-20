using System.Net;
using QuantumCore.API.Game.Types;
using QuantumCore.Networking;

namespace QuantumCore.API;

public interface IConnection
{
    Guid Id { get; }
    EPhase Phase { get; set; }

    /// <summary>Remote address of the socket, IPv4-mapped IPv6 turned into IPv4. No proxy headers: the client sends none.</summary>
    IPAddress RemoteIpAddress { get; }
    Task? ExecuteTask { get; }
    void Close(bool expected = true);
    void Send<T>(T packet) where T : IPacketSerializable;
    Task StartAsync(CancellationToken token = default);
}
