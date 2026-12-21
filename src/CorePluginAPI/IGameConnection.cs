using System.Net;
using QuantumCore.API.Core.Models;
using QuantumCore.API.Game.World;

namespace QuantumCore.API;

public interface IGameConnection : IConnection
{
    IServerBase Server { get; }
    IPAddress BoundIpAddress { get; }
    Guid? AccountId { get; set; }
    string Username { get; set; }
    IPlayerEntity? Player { get; set; }
    string Locale { get; set; }

    /// <summary>Key of the <c>TokenLogin</c> that opened this session; 0 before login.</summary>
    uint SessionKey { get; set; }

    /// <summary>Set right before a <c>Warp</c> is sent, once the player is saved: the client reconnects with the same key, so it stays valid briefly after close.</summary>
    bool WarpPending { get; set; }
    bool HandleHandshake(GcHandshakeData handshake);
}
