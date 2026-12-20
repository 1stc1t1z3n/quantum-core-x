using QuantumCore.API.Core.Models;

namespace QuantumCore.API;

public interface IAuthConnection : IConnection
{
    bool HandleHandshake(GcHandshakeData handshake);

    /// <summary>The version a client of ours sent (S2-26); null for an original client, which sends none</summary>
    Version? ClientVersion { get; set; }
}
