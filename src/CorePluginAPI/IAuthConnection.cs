using QuantumCore.API.Core.Models;

namespace QuantumCore.API;

public interface IAuthConnection : IConnection
{
    bool HandleHandshake(GcHandshakeData handshake);

    /// <summary>S2-09: wrong logins on this connection (HostingOptions.MaxLoginFailuresPerConnection)</summary>
    int LoginFailures { get; set; }
}
